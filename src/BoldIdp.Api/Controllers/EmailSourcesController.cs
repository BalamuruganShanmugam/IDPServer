using Asp.Versioning;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;
using BoldIdp.Infrastructure.EmailIntake;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace BoldIdp.Api.Controllers;

/// <summary>Email sources (S-009C §5): Microsoft 365 and Gmail mailboxes whose attachments are imported. Single tenant (ST-001).</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/email-sources")]
[Produces("application/json", "application/problem+json")]
public sealed class EmailSourcesController : ControllerBase
{
    private readonly EmailSourceService _service;
    private readonly MailboxOAuthService _oauth;
    private readonly IConfiguration _configuration;

    public EmailSourcesController(EmailSourceService service, MailboxOAuthService oauth, IConfiguration configuration)
    {
        _service = service;
        _oauth = oauth;
        _configuration = configuration;
    }

    private static readonly JsonSerializerOptions CallbackJson = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.Default };

    /// <summary>Whether sign-in is real (Live) or simulated (Fake), and which providers are configured.</summary>
    [HttpGet("settings", Name = "GetEmailIntakeSettings")]
    [Authorize(Policy = EmailIntakePermissions.Read)]
    [ProducesResponseType(typeof(EmailIntakeSettingsDto), StatusCodes.Status200OK)]
    public ActionResult<EmailIntakeSettingsDto> Settings() =>
        Ok(new EmailIntakeSettingsDto(_oauth.IsLive ? EmailIntakeOptions.LiveMode : EmailIntakeOptions.FakeMode, _oauth.ProviderStatus(), _oauth.ReadOnlyProviders()));

    /// <summary>Starts a popup sign-in. Returns the Microsoft or Google URL to open and the state to poll.</summary>
    [HttpPost("oauth/{provider}/start", Name = "StartEmailSignIn")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(OAuthStartResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public ActionResult<OAuthStartResult> StartSignIn([FromRoute] string provider, [FromBody] OAuthStartRequest request)
    {
        try
        {
            var allowed = (_configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>()).Select(o => o.Trim().TrimEnd('/')).ToArray();
            return Ok(_oauth.Start(provider, request.ClientOrigin, allowed));
        }
        catch (OAuthSignInException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest, title: "SignInUnavailable");
        }
    }

    /// <summary>
    /// Microsoft or Google redirects the popup here. Stores the connection, then tells the opener (postMessage to the client origin)
    /// and closes. Anonymous because the provider redirect carries no API headers; the single-use state protects it.
    /// </summary>
    [HttpGet("oauth/{provider}/callback", Name = "EmailSignInCallback")]
    [AllowAnonymous]
    [ApiExplorerSettings(IgnoreApi = true)]
    public async Task<ContentResult> SignInCallback([FromRoute] string provider, [FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error, [FromQuery(Name = "error_description")] string? errorDescription, CancellationToken cancellationToken)
    {
        var (result, origin) = await _oauth.HandleCallbackAsync(provider, code, state, error, errorDescription, cancellationToken);
        var payload = JsonSerializer.Serialize(new { type = "bold-idp-email-sign-in", state, status = result.Status, connectionId = result.ConnectionId, account = result.Account, error = result.Error }, CallbackJson);
        var target = JsonSerializer.Serialize(origin ?? string.Empty, CallbackJson);
        var text = HtmlEncoder.Default.Encode(result.Status == "Completed" ? $"Signed in as {result.Account}. You can close this window." : result.Error ?? "Sign-in failed.");
        Response.Headers["Cache-Control"] = "no-store";
        Response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'";
        var html = "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Bold IDP sign-in</title>"
            + "<style>body{font-family:Segoe UI,Roboto,sans-serif;padding:32px;color:#0e1a2b}</style></head><body><p>" + text + "</p>"
            + "<script>(function(){var p=" + payload + ",o=" + target + ";try{if(window.opener&&o){window.opener.postMessage(p,o);}}catch(e){}setTimeout(function(){window.close();},400);})();</script>"
            + "</body></html>";
        return Content(html, "text/html; charset=utf-8");
    }

    /// <summary>The client polls this while the popup is open (works even when the browser cuts the popup's link to the opener).</summary>
    [HttpGet("oauth/result", Name = "GetEmailSignInResult")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(OAuthSignInResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public ActionResult<OAuthSignInResult> SignInResult([FromQuery] string state)
    {
        var result = string.IsNullOrWhiteSpace(state) ? null : _oauth.GetResult(state);
        return result is null ? Problem("The sign-in expired or is unknown.", statusCode: StatusCodes.Status404NotFound, title: "SignInNotFound") : Ok(result);
    }

    [HttpGet(Name = "GetEmailSources")]
    [Authorize(Policy = EmailIntakePermissions.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<EmailSourceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<EmailSourceDto>>> List(CancellationToken cancellationToken) =>
        Ok(await _service.ListAsync(cancellationToken));

    [HttpGet("{id:guid}", Name = "GetEmailSource")]
    [Authorize(Policy = EmailIntakePermissions.Read)]
    [ProducesResponseType(typeof(EmailSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<EmailSourceDto>> Get([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.GetAsync(id, cancellationToken));

    [HttpPost(Name = "CreateEmailSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(EmailSourceDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<EmailSourceDto>> Create([FromBody] EmailSourceRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var created = await _service.CreateAsync(request, cancellationToken);
            return CreatedAtRoute("GetEmailSource", new { id = created.Id, version = "1.0" }, created);
        }
        catch (EmailSourceValidationException ex)
        {
            return Invalid(ex);
        }
    }

    [HttpPut("{id:guid}", Name = "UpdateEmailSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(EmailSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<EmailSourceDto>> Update([FromRoute] Guid id, [FromBody] EmailSourceRequest request, CancellationToken cancellationToken) =>
        Run(() => _service.UpdateAsync(id, request, cancellationToken));

    /// <summary>Stops importing and removes the saved sign-in. Imported documents and the mailbox are not changed.</summary>
    [HttpDelete("{id:guid}", Name = "DeleteEmailSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        try
        {
            await _service.DeleteAsync(id, cancellationToken);
            return NoContent();
        }
        catch (EmailSourceNotFoundException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status404NotFound, title: "EmailSourceNotFound");
        }
    }

    [HttpPost("{id:guid}/pause", Name = "PauseEmailSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(EmailSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<EmailSourceDto>> Pause([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.PauseAsync(id, cancellationToken));

    [HttpPost("{id:guid}/resume", Name = "ResumeEmailSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(EmailSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<EmailSourceDto>> Resume([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.ResumeAsync(id, cancellationToken));

    /// <summary>Resets the check timer so the mailbox is polled on the next tick (Sync / Poll now).</summary>
    [HttpPost("{id:guid}/poll-now", Name = "PollEmailSourceNow")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(EmailSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<EmailSourceDto>> PollNow([FromRoute] Guid id, CancellationToken cancellationToken) =>
        Run(() => _service.PollNowAsync(id, cancellationToken));

    /// <summary>Sign in again after the connection failed. Clears the error so polling restarts.</summary>
    [HttpPost("{id:guid}/reconnect", Name = "ReconnectEmailSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(EmailSourceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<ActionResult<EmailSourceDto>> Reconnect([FromRoute] Guid id, [FromBody] ReconnectEmailSourceRequest request, CancellationToken cancellationToken) =>
        Run(() => _service.ReconnectAsync(id, request.Account, request.ConnectionId, cancellationToken));

    /// <summary>Checks sign-in, mailbox access and folders for a source that is being added or edited.</summary>
    [HttpPost("test", Name = "TestEmailSource")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(EmailConnectionTestResultDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<EmailConnectionTestResultDto>> Test([FromBody] EmailSourceRequest request, CancellationToken cancellationToken) =>
        Ok(await _service.TestAsync(request, cancellationToken));

    /// <summary>Folders (Microsoft 365) or labels (Gmail) of a signed-in account.</summary>
    [HttpGet("folders", Name = "GetEmailSourceFolders")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ProducesResponseType(typeof(IReadOnlyList<string>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<string>>> Folders([FromQuery] string type, [FromQuery] string? account, [FromQuery] Guid? connectionId, [FromQuery] string? mailbox, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await _service.ListFoldersAsync(type, account, connectionId, mailbox, cancellationToken));
        }
        catch (EmailSourceValidationException ex)
        {
            return Invalid(ex);
        }
        catch (Exception ex) when (ex is MailboxAuthenticationException or MailboxAccessException or MailboxTransientException)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest, title: "MailboxUnavailable");
        }
    }

    /// <summary>Email activity, newest first. Page size is capped at 100.</summary>
    [HttpGet("activity", Name = "GetEmailActivity")]
    [Authorize(Policy = EmailIntakePermissions.Read)]
    [ProducesResponseType(typeof(EmailActivityPageDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<EmailActivityPageDto>> Activity([FromQuery] Guid? sourceId, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken cancellationToken = default) =>
        Ok(await _service.ListActivityAsync(sourceId, page, pageSize, cancellationToken));

    /// <summary>Development only: puts a message in the fake mailbox of a source. 404 unless EmailIntake:AllowSimulatedMail is true.</summary>
    [HttpPost("{id:guid}/simulated-messages", Name = "SimulateEmailMessage")]
    [Authorize(Policy = EmailIntakePermissions.Manage)]
    [ApiExplorerSettings(IgnoreApi = true)]
    public async Task<IActionResult> Simulate([FromRoute] Guid id, [FromBody] SimulatedMessageRequest request, [FromServices] IOptions<EmailIntakeOptions> options, [FromServices] TimeProvider clock, [FromServices] Microsoft.AspNetCore.Hosting.IWebHostEnvironment environment, CancellationToken cancellationToken)
    {
        // The fake mailbox exists only in Fake mode; Live mode never accepts simulated mail. Development only: the setting is ignored elsewhere.
        var store = HttpContext.RequestServices.GetService<FakeMailboxStore>();
        if (!environment.IsDevelopment() || !options.Value.AllowSimulatedMail || store is null)
        {
            return NotFound();
        }

        EmailSourceDto source;
        try
        {
            source = await _service.GetAsync(id, cancellationToken);
        }
        catch (EmailSourceNotFoundException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status404NotFound, title: "EmailSourceNotFound");
        }

        var attachments = new List<MailAttachment>();
        foreach (var a in request.Attachments ?? Array.Empty<SimulatedAttachment>())
        {
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(a.ContentBase64 ?? string.Empty);
            }
            catch (FormatException)
            {
                return Problem($"Attachment '{a.FileName}' is not valid base64.", statusCode: StatusCodes.Status400BadRequest, title: "InvalidAttachment");
            }

            attachments.Add(new MailAttachment(a.FileName ?? "attachment", a.ContentType ?? "application/octet-stream", bytes, a.IsInline));
        }

        var type = Enum.Parse<EmailSourceType>(source.Type);
        var mailbox = type == EmailSourceType.Microsoft365 && !string.IsNullOrWhiteSpace(source.MailboxAddress) ? source.MailboxAddress! : source.Account;
        var messageId = store.Deliver(type, mailbox, source.Folder, request.From, request.Subject, attachments, clock.GetUtcNow());
        return Ok(new { messageId });
    }

    private async Task<ActionResult<T>> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(await action());
        }
        catch (EmailSourceNotFoundException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status404NotFound, title: "EmailSourceNotFound");
        }
        catch (EmailSourceValidationException ex)
        {
            return Invalid(ex);
        }
    }

    /// <summary>400 problem+json with errors[{field,message}], the shape the client reads (describeErrorBody).</summary>
    private ObjectResult Invalid(EmailSourceValidationException ex)
    {
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "EmailSourceInvalid",
            Detail = ex.Message,
            Instance = HttpContext?.Request.Path.Value
        };
        problem.Extensions["errors"] = ex.Errors.Select(e => new { field = e.Field, message = e.Message }).ToArray();
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status400BadRequest, ContentTypes = { "application/problem+json" } };
    }
}
