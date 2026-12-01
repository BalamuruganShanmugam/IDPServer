# S-010-IMPL Server (bold-idp-server) — Part 1 of 8: Wiring edits

Read `README.md` in this folder first. Do the files below in order. Do not change any file that is not listed.

Part 1 changes eight existing files: it registers the identity services, switches authentication to bearer sessions (the development `X-User-*` test identity stays available in Development), adds the configuration sections, removes the mock sign-in endpoints that the real ones replace, and writes schema audit events. The edits refer to classes created in later parts, so the solution does not build until Part 6 is done. That is expected: do not build between parts.

| # | File | Action | Lines |
|---|---|---|---|
| 1 | `src/BoldIdp.Api/Program.cs` | EDIT | - |
| 2 | `src/BoldIdp.Application/Application.cs` | EDIT | - |
| 3 | `src/BoldIdp.Infrastructure/Infrastructure.cs` | EDIT | - |
| 4 | `src/BoldIdp.Api/Authentication/PlaceholderAuthenticationHandler.cs` | EDIT | - |
| 5 | `src/BoldIdp.Api/appsettings.json` | EDIT | - |
| 6 | `src/BoldIdp.Api/appsettings.Development.json` | EDIT | - |
| 7 | `src/BoldIdp.Api/MockContracts/MockContractControllers.cs` | EDIT | - |
| 8 | `src/BoldIdp.Api/Controllers/SchemaPackagesController.cs` | EDIT | - |

---

### 1. EDIT `src/BoldIdp.Api/Program.cs`

Why: a bearer token is checked by the new `Session` scheme; without a token the development test identity is used only when `Identity:AllowPlaceholderAuthentication` is true. Adds the admin policies.

This file already exists. Change only what is listed. Every "Find" text appears exactly once in the file; if it does not, stop and report it. Do the steps in order.

**Step 1.** Find this exact text:

~~~~csharp
builder.Services.AddAuthentication("Placeholder")
    .AddScheme<AuthenticationSchemeOptions, PlaceholderAuthenticationHandler>("Placeholder", _ => { });
~~~~

Replace it with:

~~~~csharp
// A bearer token always uses the Session scheme (built-in sign-in). Without one, the development placeholder identity
// (X-User-* headers) is used only when Identity:AllowPlaceholderAuthentication is true. Read per request so test overrides apply.
builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = SessionAuthenticationDefaults.PolicyScheme;
        options.DefaultChallengeScheme = SessionAuthenticationDefaults.PolicyScheme;
    })
    .AddPolicyScheme(SessionAuthenticationDefaults.PolicyScheme, "Session or development placeholder", options =>
    {
        options.ForwardDefaultSelector = context =>
        {
            if (context.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                return SessionAuthenticationDefaults.Scheme;
            }
~~~~

**Step 2.** Find this exact text:

~~~~csharp
builder.Services.AddAuthorization(options => { options.AddReviewPolicies(); options.AddSchemaPolicies(); });
~~~~

Replace it with:

~~~~csharp
            var allowPlaceholder = context.RequestServices
                .GetRequiredService<Microsoft.Extensions.Options.IOptions<BoldIdp.Application.Identity.IdentitySettings>>()
                .Value.AllowPlaceholderAuthentication;
            return allowPlaceholder ? SessionAuthenticationDefaults.PlaceholderScheme : SessionAuthenticationDefaults.Scheme;
        };
    })
    .AddScheme<AuthenticationSchemeOptions, PlaceholderAuthenticationHandler>(SessionAuthenticationDefaults.PlaceholderScheme, _ => { })
    .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(SessionAuthenticationDefaults.Scheme, _ => { });

builder.Services.AddAuthorization(options => { options.AddReviewPolicies(); options.AddSchemaPolicies(); BoldIdp.Application.Identity.AdminPermissions.AddAdminPolicies(options); });
~~~~

---

### 2. EDIT `src/BoldIdp.Application/Application.cs`

Why: registers the identity application services.

This file already exists. Change only what is listed. Every "Find" text appears exactly once in the file; if it does not, stop and report it. Do the steps in order.

**Step 1.** Find this exact text:

~~~~csharp
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
~~~~

Replace it with:

~~~~csharp
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        BoldIdp.Application.Identity.IdentityApplicationRegistration.AddIdentityApplication(services);
~~~~

---

### 3. EDIT `src/BoldIdp.Infrastructure/Infrastructure.cs`

Why: registers the in-memory identity stores, hashing, tokens and the email sender.

This file already exists. Change only what is listed. Every "Find" text appears exactly once in the file; if it does not, stop and report it. Do the steps in order.

**Step 1.** Find this exact text:

~~~~csharp
        services.AddSingleton<Bold.IDP.Application.Abstractions.Queue.IBackgroundJobQueue>(sp => sp.GetRequiredService<Bold.IDP.Infrastructure.Queues.InMemory.InMemoryBackgroundJobQueue>());
~~~~

Replace it with:

~~~~csharp
        services.AddSingleton<Bold.IDP.Application.Abstractions.Queue.IBackgroundJobQueue>(sp => sp.GetRequiredService<Bold.IDP.Infrastructure.Queues.InMemory.InMemoryBackgroundJobQueue>());
        BoldIdp.Infrastructure.Identity.IdentityInfrastructureRegistration.AddIdentityInfrastructure(services);
~~~~

---

### 4. EDIT `src/BoldIdp.Api/Authentication/PlaceholderAuthenticationHandler.cs`

Why: the development test identity also gets the admin permissions, narrowed by `X-User-Permissions` like the schema permissions.

This file already exists. Change only what is listed. Every "Find" text appears exactly once in the file; if it does not, stop and report it. Do the steps in order.

**Step 1.** Find this exact text:

~~~~csharp

        var identity = new ClaimsIdentity(claims, Scheme.Name);
~~~~

Replace it with:

~~~~csharp

        // Admin permissions follow the same narrowing rule as schema permissions.
        foreach (var permission in BoldIdp.Application.Identity.AdminPermissions.All)
        {
            if (string.IsNullOrWhiteSpace(requestedPermissions) || requestedPermissions.Split(',', StringSplitOptions.TrimEntries).Contains(permission))
            {
                claims.Add(new Claim(BoldIdp.Application.Identity.AdminPermissions.ClaimType, permission));
            }
        }

        var identity = new ClaimsIdentity(claims, Scheme.Name);
~~~~

---

### 5. EDIT `src/BoldIdp.Api/appsettings.json`

Why: adds the `Email` and `Identity` sections (all empty by default; sign-in without a token is off outside Development).

This file already exists. Change only what is listed. Every "Find" text appears exactly once in the file; if it does not, stop and report it. Do the steps in order.

**Step 1.** Find this exact text:

~~~~json
      }
    }
  }
~~~~

Replace it with:

~~~~json
      }
    }
  },
  "Email": {
    "Host": "",
    "Port": 587,
    "EnableSsl": true,
    "Username": "",
    "Password": "",
    "FromAddress": "",
    "FromName": "Bold IDP",
    "TimeoutSeconds": 30
  },
  "Identity": {
    "AllowPlaceholderAuthentication": false,
    "InvitationBaseUrl": "",
    "SessionLifetimeHours": 8,
    "PasswordIterations": 310000,
    "BootstrapAdmin": {
      "Name": "",
      "Email": "",
      "Password": ""
    }
  }
~~~~

---

### 6. EDIT `src/BoldIdp.Api/appsettings.Development.json`

Why: Development allows the test identity and creates the bootstrap administrator john@bold-idp.local / demo1234.

This file already exists. Change only what is listed. Every "Find" text appears exactly once in the file; if it does not, stop and report it. Do the steps in order.

**Step 1.** Find this exact text:

~~~~json
      "RetentionYears": 7
    }
  }
~~~~

Replace it with:

~~~~json
      "RetentionYears": 7
    }
  },
  "Identity": {
    "AllowPlaceholderAuthentication": true,
    "InvitationBaseUrl": "http://localhost:5173",
    "BootstrapAdmin": {
      "Name": "John",
      "Email": "john@bold-idp.local",
      "Password": "demo1234"
    }
  }
~~~~

---

### 7. EDIT `src/BoldIdp.Api/MockContracts/MockContractControllers.cs`

Why: the mock `AuthController` (login, logout, session, forgot-password, reset-password) is removed; the real `AuthController` (Part 6) serves those routes.

This file already exists. Change only what is listed. Every "Find" text appears exactly once in the file; if it does not, stop and report it. Do the steps in order.

**Step 1.** Find this exact text:

~~~~csharp
/// Exposes mock authentication endpoints for contract and documentation scenarios.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/auth")]
public sealed class AuthController : ControllerBase
{
    /// <summary>
    /// Simulates a login operation.
    /// </summary>
    /// <returns>The mock login response.</returns>
    [HttpPost("login")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> Login() => Ok(MockContractPayloads.LoginResponse());

    /// <summary>
    /// Simulates a logout operation.
    /// </summary>
    /// <returns>The mock logout response.</returns>
    [HttpPost("logout")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> Logout() => Ok(MockContractPayloads.LogoutResponse());

    /// <summary>
    /// Returns the current mock session details.
    /// </summary>
    /// <returns>The mock session response.</returns>
    [HttpGet("session")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> Session() => Ok(MockContractPayloads.LoginResponse());

    /// <summary>
    /// Simulates a forgot-password flow.
    /// </summary>
    /// <returns>The mock forgot-password response.</returns>
    [HttpPost("forgot-password")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> ForgotPassword() => Ok(MockContractPayloads.ForgotPasswordResponse());

    /// <summary>
    /// Simulates a password reset flow.
    /// </summary>
    /// <returns>The mock reset-password response.</returns>
    [HttpPost("reset-password")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public ActionResult<object> ResetPassword() => Ok(MockContractPayloads.ResetPasswordResponse());
}

/// <summary>
~~~~

Replace it with:

~~~~csharp

~~~~

**Step 2.** Find this exact text:

~~~~csharp
/// <summary>

/// Exposes mock tenant endpoints for contract and documentation scenarios.
~~~~

Replace it with:

~~~~csharp
/// <summary>
/// Exposes mock tenant endpoints for contract and documentation scenarios.
~~~~

---

### 8. EDIT `src/BoldIdp.Api/Controllers/SchemaPackagesController.cs`

Why: writes Schema Created / Updated / Cloned / Published / Deleted events to the admin audit log when those operations succeed. The constructor and every response stay unchanged.

This file already exists. Change only what is listed. Every "Find" text appears exactly once in the file; if it does not, stop and report it. Do the steps in order.

**Step 1.** Find this exact text:

~~~~csharp
using BoldIdp.Api.Services;
~~~~

Replace it with:

~~~~csharp
using BoldIdp.Api.Services;
using BoldIdp.Application.Identity;
~~~~

**Step 2.** Find this exact text:

~~~~csharp
        var result = await _mediator.Send(new CreateBlankPackageCommand(body, CanManage), cancellationToken);
        if (result.Outcome != SchemaPackageOutcome.Success) return ToResult(result);
        SetETag(result.Package!);
~~~~

Replace it with:

~~~~csharp
        var result = await _mediator.Send(new CreateBlankPackageCommand(body, CanManage), cancellationToken);
        if (result.Outcome != SchemaPackageOutcome.Success) return ToResult(result);
        await AuditSchemaAsync(AdminAuditActions.SchemaCreated, result.Package, null, cancellationToken);
        SetETag(result.Package!);
~~~~

**Step 3.** Find this exact text:

~~~~csharp
        SaveAsync(packageId, new SchemaArtifactChange(body), ct);
~~~~

Replace it with:

~~~~csharp
        SaveAndAuditAsync(packageId, new SchemaArtifactChange(body), ct);
~~~~

**Step 4.** Find this exact text:

~~~~csharp
        SaveAsync(packageId, new PackageContentChange(body), ct);
~~~~

Replace it with:

~~~~csharp
        SaveAndAuditAsync(packageId, new PackageContentChange(body), ct);
~~~~

**Step 5.** Find this exact text:

~~~~csharp
        var result = await _mediator.Send(new DuplicatePackageCommand(packageId, body, CanManage), cancellationToken);
        if (result.Outcome != SchemaPackageOutcome.Success) return ToResult(result);
        SetETag(result.Package!);
~~~~

Replace it with:

~~~~csharp
        var result = await _mediator.Send(new DuplicatePackageCommand(packageId, body, CanManage), cancellationToken);
        if (result.Outcome != SchemaPackageOutcome.Success) return ToResult(result);
        await AuditSchemaAsync(AdminAuditActions.SchemaCloned, result.Package, $"From: {packageId}", cancellationToken);
        SetETag(result.Package!);
~~~~

**Step 6.** Find this exact text:

~~~~csharp
        if (result.Outcome != SchemaPackageOutcome.Success) return ToResult(result);
        SetETag(result.Package!);
~~~~

Replace it with:

~~~~csharp
        if (result.Outcome != SchemaPackageOutcome.Success) return ToResult(result);
        await AuditSchemaAsync(AdminAuditActions.SchemaCloned, result.Package, $"From: {packageId}", cancellationToken);
        SetETag(result.Package!);
~~~~

**Step 7.** Find this exact text:

~~~~csharp
    public async Task<IActionResult> Enable(string packageId, CancellationToken cancellationToken) =>
        ToResult(await _mediator.Send(new SetPackageEnabledCommand(packageId, true, CanManage), cancellationToken));
~~~~

Replace it with:

~~~~csharp
    public async Task<IActionResult> Enable(string packageId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new SetPackageEnabledCommand(packageId, true, CanManage), cancellationToken);
        if (result.Outcome == SchemaPackageOutcome.Success)
        {
            await AuditSchemaAsync(AdminAuditActions.SchemaPublished, result.Package, null, cancellationToken);
        }

        return ToResult(result);
    }
~~~~

**Step 8.** Find this exact text:

~~~~csharp
    public async Task<IActionResult> Delete(string packageId, [FromQuery] string? reason, CancellationToken cancellationToken) =>
        ToResult(await _mediator.Send(new ArchivePackageCommand(packageId, reason, ActorId, CanManage), cancellationToken));
~~~~

Replace it with:

~~~~csharp
    public async Task<IActionResult> Delete(string packageId, [FromQuery] string? reason, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new ArchivePackageCommand(packageId, reason, ActorId, CanManage), cancellationToken);
        if (result.Outcome == SchemaPackageOutcome.Success)
        {
            await AuditSchemaAsync(AdminAuditActions.SchemaDeleted, result.Package, null, cancellationToken);
        }

        return ToResult(result);
    }
~~~~

**Step 9.** Find this exact text:

~~~~csharp
            case ImportOutcome.Imported:
~~~~

Replace it with:

~~~~csharp
            case ImportOutcome.Imported:
                await AuditSchemaAsync(AdminAuditActions.SchemaCreated, result.Response!.Package, null, cancellationToken);
~~~~

**Step 10.** Find this exact text:

~~~~csharp

    private IActionResult ToResult(SchemaPackageResult result)
~~~~

Replace it with:

~~~~csharp

    /// <summary>S06: writes a Schema admin audit event. Never throws; auditing must not break the schema API.</summary>
    private async Task AuditSchemaAsync(string action, SchemaPackageDetailDto? package, string? details, CancellationToken ct)
    {
        if (package is null)
        {
            return;
        }

        var audit = HttpContext?.RequestServices.GetService(typeof(AdminAuditLog)) as AdminAuditLog;
        if (audit is null)
        {
            return;
        }

        var id = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        var actor = new AdminActor(Guid.TryParse(id, out var g) && g != Guid.Empty ? g : null, User.FindFirstValue(ClaimTypes.Name) ?? "Unknown user");
        try
        {
            await audit.WriteAsync(action, actor, AuditTarget.ForSchema(package.Summary.Id, package.Summary.SchemaName), details, ct);
        }
        catch (Exception)
        {
            // Auditing is best effort for the schema API; the operation already succeeded.
        }
    }

    /// <summary>S06: SaveAsync plus a Schema Updated event on success. Used only by Save and SaveSchema.</summary>
    private async Task<IActionResult> SaveAndAuditAsync(string packageId, PackageArtifactChange change, CancellationToken ct)
    {
        var result = await _mediator.Send(new SaveArtifactCommand(packageId, ExpectedVersion, change, CanManage), ct);
        if (result.Outcome == SchemaPackageOutcome.Success)
        {
            await AuditSchemaAsync(AdminAuditActions.SchemaUpdated, result.Package, null, ct);
        }

        return ToResult(result);
    }

    private IActionResult ToResult(SchemaPackageResult result)
~~~~

---

When every file above is done, continue with Part 2.
