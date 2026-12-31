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

namespace BoldIdp.Server;

/// <summary>The Bold IDP web server: settings, services, request pipeline and endpoints. Started by the BoldIdp.Api program.</summary>
public static class ServerApp
{
    /// <summary>Starts the server and returns when it stops.</summary>
    public static void Run(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Host.UseSerilog((context, services, loggerConfiguration) => loggerConfiguration
            .ReadFrom.Configuration(context.Configuration)
            .ReadFrom.Services(services)
            .Enrich.FromLogContext());
        // The console sink comes from configuration (Serilog:WriteTo in appsettings.json). Adding .WriteTo.Console() here as well
        // printed every log line twice.

        // The controllers are in this project and not in the start-up program, where ASP.NET Core looks first.
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(ServerApp).Assembly)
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
        // Simulated mailboxes are for development only. Added last, so it wins over every other setting source.
        if (!builder.Environment.IsDevelopment())
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EmailIntake:ConnectorMode"] = BoldIdp.Application.EmailIntake.EmailIntakeOptions.LiveMode
            });
        }

        builder.Services.AddApplication();
        builder.Services.AddInfrastructure(builder.Configuration);
        builder.Services.AddScoped<IViewerContextResolver, ViewerContextResolver>();

        var corsOrigins = PublicUrl.AllowedOrigins(builder.Configuration);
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
                    .WithExposedHeaders("Content-Disposition", "Content-Length", "Content-Range", "Accept-Ranges", "X-Correlation-Id", "ETag", "X-Destinations-Updated", "X-Documents-Reprocessing", "X-Columns-Not-Renamed", "X-Total-Count");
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

                    // Development only: outside Development the setting is ignored, so it cannot be switched on in production.
                    var allowPlaceholder = builder.Environment.IsDevelopment()
                        && context.RequestServices
                            .GetRequiredService<Microsoft.Extensions.Options.IOptions<BoldIdp.Application.Identity.IdentitySettings>>()
                            .Value.AllowPlaceholderAuthentication;
                    return allowPlaceholder ? SessionAuthenticationDefaults.PlaceholderScheme : SessionAuthenticationDefaults.Scheme;
                };
            })
            .AddScheme<AuthenticationSchemeOptions, PlaceholderAuthenticationHandler>(SessionAuthenticationDefaults.PlaceholderScheme, _ => { })
            .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(SessionAuthenticationDefaults.Scheme, _ => { });

        // Every endpoint requires a signed-in caller unless it opts out with [AllowAnonymous] (sign-in, invitations, inbound webhooks, health).
        builder.Services.AddAuthorization(options => { options.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(); options.AddReviewPolicies(); options.AddSchemaPolicies(); BoldIdp.Application.EmailIntake.EmailIntakePermissions.AddEmailIntakePolicies(options); BoldIdp.Application.Identity.AdminPermissions.AddAdminPolicies(options); BoldIdp.Application.Identity.AnalyticsPermissions.AddAnalyticsPolicies(options); BoldIdp.Application.Identity.DocumentPermissions.AddDocumentPolicies(options); });

        builder.Services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live", "ready"])
            .AddCheck<BoldIdp.Application.Health.PlaceholderReviewDependenciesHealthCheck>("review-placeholders", tags: ["ready"])
            .AddCheck<BoldIdp.Application.Health.SyncfusionConfigurationHealthCheck>("syncfusion", tags: ["ready"])
            .AddCheck<BoldIdp.Application.Processing.ProcessingWorkerHealthCheck>("processing-worker", tags: ["ready"]);

        // A random in-process audit key is for Development only; outside Development the setting is ignored, so it cannot be switched on in production.
        builder.Services.PostConfigure<BoldIdp.Application.Reviews.Audit.AuditIntegrityOptions>(options =>
        {
            if (!builder.Environment.IsDevelopment())
            {
                options.AllowEphemeralKey = false;
            }
        });

        // Sign-in, invitation and password-reset endpoints are open to anyone, so each client address may call them at most
        // 20 times a minute to slow password guessing. In-process test hosts have no client address and are not limited.
        const int authRequestsPerMinute = BoldIdp.Application.Identity.AuthService.AttemptsPerMinute;
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(BoldIdp.Api.Controllers.AuthController.RateLimitPolicy, context =>
            {
                var address = context.Connection.RemoteIpAddress;
                return address is null || authRequestsPerMinute <= 0
                    ? System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("none")
                    : System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(address.ToString(), _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                    {
                        PermitLimit = authRequestsPerMinute,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    });
            });
        });

        // Behind the Frontend image's nginx (or any reverse proxy), the client address arrives in X-Forwarded-For. Trust it only from
        // loopback and private networks (Docker, Kubernetes, on-prem LANs), so the sign-in rate limit counts each user and a caller
        // connecting directly cannot fake its address. Extra proxy networks: Security:TrustedProxyNetworks (CIDR list).
        builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
            foreach (var network in new[] { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7" }
                         .Concat(builder.Configuration.GetSection("Security:TrustedProxyNetworks").Get<string[]>() ?? []))
            {
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
            }
        });

        var app = builder.Build();

        // The in-memory database loses every document on restart. Outside development it is refused, so a missing Database:Provider is noticed
        // at the first start and not after the first restart. Database:AllowInMemory=true permits it on purpose, for example for an image test.
        var databaseOptions = app.Configuration.GetSection("Database").Get<BoldIdp.Infrastructure.DatabaseOptions>() ?? new BoldIdp.Infrastructure.DatabaseOptions();
        if (app.Environment.EnvironmentName is not ("Development" or "Testing")
            && BoldIdp.Infrastructure.Persistence.DatabaseProviderResolver.Resolve(databaseOptions) == BoldIdp.Infrastructure.Persistence.DatabaseProvider.InMemory
            && !app.Configuration.GetValue("Database:AllowInMemory", false))
        {
            throw new InvalidOperationException(
                "Database:Provider is not set, so all data would be lost on every restart. Set it to PostgreSql or SqlServer, together with Database:ConnectionString.");
        }

        // Created now and not when the first secret is saved: outside development it throws without an encryption key, so the server does not start.
        app.Services.GetRequiredService<BoldIdp.Application.Abstractions.ISecretProtector>();

        app.UseForwardedHeaders();

        BoldIdp.Application.Health.SyncfusionLicenseBootstrapper.Register(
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

        BoldIdp.Application.Health.PlaceholderReviewStartup.LogPlaceholderWarnings(
            app.Services, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("ReviewStartup"));

        // Say at start-up whether invitation and password reset emails will be sent (Email section, user secrets or Email__* variables).
        var emailSettings = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<BoldIdp.Infrastructure.Identity.EmailSettings>>().Value;
        var emailLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("EmailStartup");
        if (emailSettings.IsConfigured)
        {
            emailLogger.LogInformation("Email sending is on: {Host}:{Port}, from {Username}, sign-in {SignIn}.",
                emailSettings.Host, emailSettings.Port, emailSettings.Username, string.IsNullOrWhiteSpace(emailSettings.Password) ? "none" : "password set");
        }
        else
        {
            emailLogger.LogWarning("Email sending is off: set Email:Host, and Email:Username to an email address, which is also the sender (environment {Environment}). Administrators copy invitation and reset links in Admin > Users.",
                app.Environment.EnvironmentName);
        }

        // Only a warning: uploads and processing work without it.
        if (PublicUrl.Get(app.Configuration) is null)
        {
            app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("PublicUrlStartup").LogWarning(
                "App:PublicUrl is missing or is not a full address such as https://idp.company.com. Invitation and password reset links point to {Fallback}, and Microsoft or Google mailbox sign-in may be refused.",
                BoldIdp.Application.Identity.IdentitySettings.DefaultInvitationBaseUrl);
        }

        app.UseSerilogRequestLogging();
        app.UseRouting();
        app.UseCors("ClientApp");
        app.UseRateLimiter();

        // The API description lists every endpoint and needs no sign-in, so production does not serve it.
        if (!app.Environment.IsProduction())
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
        }).AllowAnonymous();

        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = healthCheck => healthCheck.Tags.Contains("ready")
        }).AllowAnonymous();

        // Same checks as /health/ready, but the body says which check is unhealthy and why. /health/ready keeps its plain-text body for the probes that read it.
        app.MapHealthChecks("/health/details", new HealthCheckOptions
        {
            Predicate = healthCheck => healthCheck.Tags.Contains("ready"),
            ResponseWriter = BoldIdp.Api.Configuration.HealthResponseWriter.WriteAsync
        }).AllowAnonymous();


        app.MapGet("/", () => app.Environment.IsProduction() ? Results.Text("Bold IDP server is running.") : Results.Redirect("/swagger")).AllowAnonymous();

        app.Run();
    }
}
