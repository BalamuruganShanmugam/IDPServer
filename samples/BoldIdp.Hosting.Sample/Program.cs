using System.Security.Claims;
using System.Security.Cryptography;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

// A small web app of another team. It has its own page and its own addresses, and uses Bold IDP through C# methods.
// Start with SignIn=App (this app signs users in) or SignIn=BoldIdp (Bold IDP signs users in).
var builder = WebApplication.CreateBuilder(args);
var signIn = builder.Configuration.GetValue("SignIn", BoldIdpSignIn.App);

builder.Services.AddBoldIdp(o =>
{
    o.SignIn = signIn;
    o.DatabaseProvider = builder.Configuration["BoldIdp:DatabaseProvider"] ?? "InMemory"; // InMemory: Development only
    o.ConnectionString = builder.Configuration["BoldIdp:ConnectionString"];
    o.StorageRootPath = Path.Combine(builder.Environment.ContentRootPath, "App_Data", "files");
    // Without a database nothing is kept, so a new key for each start is fine. With a database, always use the same key.
    o.SecretEncryptionKey = builder.Configuration["BoldIdp:Key"]
        ?? (builder.Environment.IsDevelopment() && o.DatabaseProvider == "InMemory" ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) : null);
    o.Settings["Syncfusion:LicenseKey"] = builder.Configuration["Syncfusion:LicenseKey"];
    o.Settings["ApiIntake:DataProtectionKeysPath"] = Path.Combine(builder.Environment.ContentRootPath, "App_Data", "keys");
    foreach (var name in new[] { "Name", "Email", "Password" }) // the first administrator, for SignIn=BoldIdp
    {
        o.Settings[$"Identity:BootstrapAdmin:{name}"] = builder.Configuration[$"FirstAdmin:{name}"];
    }
});

// This app's own sign-in: a cookie that scripts and other sites cannot use.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Events.OnRedirectToLogin = context => { context.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
});
builder.Services.AddAuthorization();

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

// Bold IDP's errors as this app's answers.
app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (BoldIdpException ex)
    {
        context.Response.StatusCode = ex switch
        {
            BoldIdpSignInRequiredException => 401,
            BoldIdpForbiddenException => 403,
            BoldIdpNotFoundException => 404,
            BoldIdpConflictException => 409,
            BoldIdpLockedException => 423,
            BoldIdpTooManyAttemptsException => 429,
            _ => 400
        };
        await context.Response.WriteAsJsonAsync(new { error = ex.Message, fields = (ex as BoldIdpValidationException)?.Errors });
    }
});

// Whether Bold IDP is ready, for example for a monitoring tool. The details stay inside.
app.MapGet("/health", async (IBoldIdpClient idp, CancellationToken ct) =>
    (await idp.Health.CheckAsync(ct)).Status is "Unhealthy" ? Results.StatusCode(503) : Results.Ok());

app.MapGet("/sign-in", () => new { way = signIn.ToString() });

if (signIn == BoldIdpSignIn.App)
{
    // DEMO ONLY: anyone may pick a user. A real app checks a password or uses its company sign-in here.
    var users = new Dictionary<string, (Guid Id, string Role)>
    {
        ["Ravi"] = (Guid.Parse("5b0b6a54-7a53-4c0e-9d5a-0d6c3f0e1a01"), "DocumentProcessor"),
        ["Priya"] = (Guid.Parse("5b0b6a54-7a53-4c0e-9d5a-0d6c3f0e1a02"), "ManualReviewOperator"),
    };
    if (app.Environment.IsDevelopment())
    {
        app.MapPost("/sign-in", async (DemoSignIn body, HttpContext context) =>
        {
            if (!users.TryGetValue(body.Name, out var user)) return Results.Unauthorized();
            await context.SignInAsync(Principal(new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Name, body.Name), new Claim(ClaimTypes.Role, user.Role)));
            return Results.NoContent();
        });
    }

    app.MapPost("/sign-out", async (HttpContext context) => { await context.SignOutAsync(); return Results.NoContent(); });
}
else
{
    app.MapPost("/sign-in", async (PasswordSignIn body, IBoldIdpClient idp, HttpContext context) =>
    {
        var login = await idp.Auth.LoginAsync(body.Email, body.Password, context.Connection.RemoteIpAddress!.ToString(), context.RequestAborted);
        await context.SignInAsync(Principal(new Claim(ClaimTypes.Name, login.User.UserName), new Claim("bold-idp-token", login.AccessToken))); // the cookie is encrypted
        return Results.NoContent();
    });
    app.MapPost("/sign-out", async (IBoldIdpClient idp, HttpContext context) =>
    {
        await idp.Auth.LogoutAsync(Caller(context.User));
        await context.SignOutAsync();
        return Results.NoContent();
    }).RequireAuthorization();
}

var api = app.MapGroup("/api").RequireAuthorization();

api.MapPost("/documents", async (HttpRequest request, IBoldIdpClient idp, ClaimsPrincipal user, CancellationToken ct) =>
{
    var file = (await request.ReadFormAsync(ct)).Files.GetFile("file");
    if (file is null) return Results.BadRequest(new { error = "Choose a file." });
    using var content = new MemoryStream();
    await file.CopyToAsync(content, ct);
    return Results.Ok(await idp.Documents.UploadAsync(Caller(user), file.FileName, file.ContentType, content.ToArray(), cancellationToken: ct));
});
api.MapGet("/documents/{id:guid}/status", (Guid id, IBoldIdpClient idp, ClaimsPrincipal user, CancellationToken ct) => idp.Documents.GetStatusAsync(Caller(user), id, ct));
api.MapGet("/documents/{id:guid}/data", async (Guid id, IBoldIdpClient idp, ClaimsPrincipal user, CancellationToken ct) =>
{
    var file = await idp.Documents.ExportDataAsync(Caller(user), id, "json", ct);
    return Results.File(file.Content, file.ContentType, file.FileName);
});

api.MapGet("/reviews", (IBoldIdpClient idp, ClaimsPrincipal user, CancellationToken ct) => idp.Reviews.ListAsync(Caller(user), new ReviewFilter { Status = ["NeedsReview", "InReview"] }, ct));
api.MapPost("/reviews/{id:guid}/open", async (Guid id, IBoldIdpClient idp, ClaimsPrincipal user, CancellationToken ct) =>
{
    var opened = await idp.Reviews.LockAsync(Caller(user), id, cancellationToken: ct);
    var review = await idp.Reviews.GetAsync(Caller(user), id, ct);
    return new { opened, review.Fields, review.Approval };
});
api.MapPost("/reviews/{id:guid}/keep", (Guid id, KeepOpen body, IBoldIdpClient idp, ClaimsPrincipal user, CancellationToken ct) =>
    idp.Reviews.KeepLockAsync(Caller(user), id, body.SessionId, body.LockGeneration, cancellationToken: ct));
api.MapPost("/reviews/{id:guid}/approve", async (Guid id, Approval body, IBoldIdpClient idp, ClaimsPrincipal user, CancellationToken ct) =>
{
    var saved = await idp.Reviews.SaveDraftAsync(Caller(user), id, new SaveReviewDraft
    {
        RowVersion = body.RowVersion, SessionId = body.SessionId, LockGeneration = body.LockGeneration,
        Fields = [.. body.Fields.Select(f => new ModifiedFieldDto(f.FieldId, f.Value))]
    }, ct);
    return await idp.Reviews.ApproveAsync(Caller(user), id, new ApproveReview { RowVersion = saved.RowVersion, SessionId = body.SessionId, LockGeneration = body.LockGeneration }, ct);
});
api.MapPost("/reviews/{id:guid}/close", async (Guid id, KeepOpen body, IBoldIdpClient idp, ClaimsPrincipal user, CancellationToken ct) =>
{
    await idp.Reviews.UnlockAsync(Caller(user), id, body.SessionId, cancellationToken: ct);
    return Results.NoContent();
});

app.Run();

// The one place that differs between the two login ways.
BoldIdpCaller Caller(ClaimsPrincipal user) => signIn == BoldIdpSignIn.App
    ? BoldIdpCaller.FromApp(Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!), user.Identity!.Name!, [BoldIdpRole.Parse(user.FindFirstValue(ClaimTypes.Role)!)])
    : BoldIdpCaller.FromSession(user.FindFirstValue("bold-idp-token")!);

static ClaimsPrincipal Principal(params Claim[] claims) => new(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));

internal sealed record DemoSignIn(string Name);
internal sealed record PasswordSignIn(string Email, string Password);
internal sealed record KeepOpen(Guid SessionId, long LockGeneration);
internal sealed record FieldValue(Guid FieldId, string? Value);
internal sealed record Approval(string RowVersion, Guid SessionId, long LockGeneration, IReadOnlyList<FieldValue> Fields);
