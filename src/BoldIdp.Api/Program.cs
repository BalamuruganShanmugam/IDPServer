using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.SchemaPackages;
using Asp.Versioning;
using BoldIdp.Api.Authentication;
using BoldIdp.Api.Configuration;
using BoldIdp.Api.Middlewares;
using BoldIdp.Api.Services;
using BoldIdp.Application;
using BoldIdp.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.OpenApi;
using System.Reflection;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, services, loggerConfiguration) => loggerConfiguration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext());
// The console sink comes from configuration (Serilog:WriteTo in appsettings.json). Adding .WriteTo.Console() here as well
// printed every log line twice.

builder.Services.AddControllers()
    .ConfigureApiBehaviorOptions(options =>
    {
        var defaultFactory = options.InvalidModelStateResponseFactory;
        options.InvalidModelStateResponseFactory = context =>
        {
            if (!context.HttpContext.Request.Path.StartsWithSegments(ReviewProblemDetailsMiddleware.PathPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return defaultFactory(context);
            }

            // S-004R 2.11: binding failures on review routes use the same problem+json contract as validation failures.
            var errors = context.ModelState
                .SelectMany(e => e.Value!.Errors.Select(x => new BoldIdp.Application.Reviews.Contracts.ValidationErrorDto(
                    e.Key.Length == 0 ? "request" : char.ToLowerInvariant(e.Key[0]) + e.Key[1..], "The value is not valid.", "InvalidValue")))
                .ToList();
            var problem = BoldIdp.Application.Reviews.Errors.ReviewProblemMapper.Map(
                new BoldIdp.Application.Reviews.Errors.ReviewRequestValidationException(errors),
                context.HttpContext.Request.Path, BoldIdp.SharedKernel.CorrelationContext.Current);
            return new Microsoft.AspNetCore.Mvc.ContentResult
            {
                StatusCode = 400,
                ContentType = "application/problem+json",
                Content = System.Text.Json.JsonSerializer.Serialize(problem, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
            };
        };
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddScoped<IViewerContextResolver, ViewerContextResolver>();

var corsOrigins = (builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>())
    .Select(o => o.Trim().TrimEnd('/'))
    .Where(o => o.Length > 0)
    .Distinct(StringComparer.OrdinalIgnoreCase)
    .ToArray();
if (corsOrigins.Any(o => o.Contains('*')))
{
    throw new InvalidOperationException("Cors:AllowedOrigins must list explicit origins; wildcards are not permitted.");
}

builder.Services.AddCors(options =>
{
    options.AddPolicy("ClientApp", policy =>
    {
        // Bearer/header based auth: credentials are not required, so AllowCredentials is intentionally not enabled.
        policy.WithOrigins(corsOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .WithExposedHeaders("Content-Disposition", "Content-Length", "Content-Range", "Accept-Ranges", "X-Correlation-Id", "ETag", "X-Destinations-Updated", "X-Documents-Reprocessing");
    });
});

builder.Services.AddApiVersioning(options =>
{
    options.DefaultApiVersion = new ApiVersion(1, 0);
    options.AssumeDefaultVersionWhenUnspecified = true;
    options.ReportApiVersions = true;
    options.ApiVersionReader = new UrlSegmentApiVersionReader();
});

builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Bold IDP Server API",
        Version = "v1",
        Description = "Enterprise IDP server foundation for Bold IDP."
    });

    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath))
    {
        options.IncludeXmlComments(xmlPath);
    }
});

// OpenTelemetry is intentionally deferred for now and can be reintroduced later
// as part of a future specification or harness setup when observability is
// explicitly required.
// builder.Services.AddOpenTelemetry()
//     .ConfigureResource(resource => resource.AddService("BoldIdp.Api"))
//     .WithTracing(tracing => tracing
//         .AddAspNetCoreInstrumentation()
//         .AddHttpClientInstrumentation()
//         .AddConsoleExporter())
//     .WithMetrics(metrics => metrics
//         .AddAspNetCoreInstrumentation()
//         .AddHttpClientInstrumentation()
//         .AddRuntimeInstrumentation()
//         .AddConsoleExporter());

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<BoldIdp.Application.Reviews.Audit.IAuditRequestContext, BoldIdp.Api.Configuration.HttpAuditRequestContext>();
builder.Services.AddScoped<BoldIdp.Application.Identity.ICallerPrincipalAccessor, BoldIdp.Api.Configuration.HttpCallerPrincipalAccessor>();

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

            var allowPlaceholder = context.RequestServices
                .GetRequiredService<Microsoft.Extensions.Options.IOptions<BoldIdp.Application.Identity.IdentitySettings>>()
                .Value.AllowPlaceholderAuthentication;
            return allowPlaceholder ? SessionAuthenticationDefaults.PlaceholderScheme : SessionAuthenticationDefaults.Scheme;
        };
    })
    .AddScheme<AuthenticationSchemeOptions, PlaceholderAuthenticationHandler>(SessionAuthenticationDefaults.PlaceholderScheme, _ => { })
    .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(SessionAuthenticationDefaults.Scheme, _ => { });

builder.Services.AddAuthorization(options => { options.AddReviewPolicies(); options.AddSchemaPolicies(); BoldIdp.Application.EmailIntake.EmailIntakePermissions.AddEmailIntakePolicies(options); BoldIdp.Application.Identity.AdminPermissions.AddAdminPolicies(options); BoldIdp.Application.Identity.AnalyticsPermissions.AddAnalyticsPolicies(options); BoldIdp.Application.Identity.DocumentPermissions.AddDocumentPolicies(options); });

builder.Services.AddHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live", "ready"])
    .AddCheck<BoldIdp.Api.Configuration.PlaceholderReviewDependenciesHealthCheck>("review-placeholders", tags: ["ready"])
    .AddCheck<BoldIdp.Api.Configuration.SyncfusionConfigurationHealthCheck>("syncfusion", tags: ["ready"])
    .AddCheck<BoldIdp.Application.Processing.ProcessingWorkerHealthCheck>("processing-worker", tags: ["ready"]);

builder.Services.AddOptions<BoldIdp.Api.Configuration.ApiOptions>()
    .BindConfiguration("Api")
    ;

var app = builder.Build();

SyncfusionLicenseBootstrapper.Register(
    app.Configuration["Syncfusion:LicenseKey"],
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("BoldIdp.Syncfusion"));

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<ReviewMetricsMiddleware>();
app.UseMiddleware<RequestLoggingMiddleware>();
app.UseMiddleware<ResponseStandardizationMiddleware>();
app.UseMiddleware<GlobalExceptionMiddleware>();
app.UseMiddleware<ReviewProblemDetailsMiddleware>();
app.UseMiddleware<MonitoringProblemDetailsMiddleware>();
app.UseMiddleware<ValidationMiddleware>();

BoldIdp.Api.Configuration.PlaceholderReviewStartup.LogPlaceholderWarnings(
    app.Services, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("ReviewStartup"));

// Say at start-up whether invitation and password reset emails will be sent (Email section, user secrets or Email__* variables).
var emailSettings = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<BoldIdp.Infrastructure.Identity.EmailSettings>>().Value;
var emailLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("EmailStartup");
if (emailSettings.IsConfigured)
{
    emailLogger.LogInformation("Email sending is on: {Host}:{Port}, TLS {EnableSsl}, from {FromAddress}, sign-in {HasUser}.",
        emailSettings.Host, emailSettings.Port, emailSettings.EnableSsl, emailSettings.FromAddress, string.IsNullOrWhiteSpace(emailSettings.Username) ? "none" : "user name set");
}
else
{
    emailLogger.LogWarning("Email sending is off: Email:Host and Email:FromAddress must both be set (environment {Environment}). Invitation and reset links are only written to this log.",
        app.Environment.EnvironmentName);
}

app.UseSerilogRequestLogging();
app.UseRouting();
app.UseCors("ClientApp");

if (app.Environment.IsDevelopment())
{
    app.UseSwagger(o => o.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_1);
    app.UseSwaggerUI();
}
else
{
    app.UseSwagger(o => o.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_1);
    app.UseSwaggerUI();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = healthCheck => healthCheck.Tags.Contains("live")
});

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = healthCheck => healthCheck.Tags.Contains("ready")
});

// Same checks as /health/ready, but the body says which check is unhealthy and why. /health/ready keeps its plain-text body for the probes that read it.
app.MapHealthChecks("/health/details", new HealthCheckOptions
{
    Predicate = healthCheck => healthCheck.Tags.Contains("ready"),
    ResponseWriter = BoldIdp.Api.Configuration.HealthResponseWriter.WriteAsync
});

app.MapGet("/", () => Results.Redirect("/swagger"));

app.Run();

/// <summary>
/// Exposes the application entry point for hosting and integration tests.
/// </summary>
public partial class Program
{
}