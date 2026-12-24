using BoldIdp.Contracts.Documents;
using BoldIdp.Application.Documents;
using BoldIdp.Domain.EmailIntake;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.EmailIntake;

/// <summary>Integrations permissions used by email sources (S-009C §5). Policy name equals the permission.</summary>
public static class EmailIntakePermissions
{
    public const string ClaimType = "integration_permission";

    public const string Read = "Integrations.Read";
    public const string Manage = "Integrations.Manage";

    public static IReadOnlyList<string> All { get; } = new[] { Read, Manage };

    public static AuthorizationOptions AddEmailIntakePolicies(this AuthorizationOptions options)
    {
        foreach (var permission in All)
        {
            options.AddPolicy(permission, policy => policy.RequireAuthenticatedUser().RequireClaim(ClaimType, permission));
        }

        return options;
    }
}

/// <summary>Sends one attachment through <see cref="UploadDocumentCommand"/> with SourceSystem "Email".</summary>
public sealed class MediatorEmailDocumentIngestor : IEmailDocumentIngestor
{
    public const string SourceSystem = "Email";

    private readonly IServiceScopeFactory _scopes;

    public MediatorEmailDocumentIngestor(IServiceScopeFactory scopes) => _scopes = scopes;

    public async Task<Guid> IngestAsync(EmailSource source, MailMessage message, MailAttachment attachment, CancellationToken cancellationToken = default)
    {
        using var scope = _scopes.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var response = await mediator.Send(new UploadDocumentCommand(new UploadDocumentRequest
        {
            TenantId = source.TenantId,
            FileName = NormalizeFileName(attachment.FileName, attachment.ContentType),
            ContentType = NormalizeContentType(attachment.FileName, attachment.ContentType),
            ContentBytes = attachment.Content,
            SourceSystem = SourceSystem
        }), cancellationToken);
        return response.DocumentId;
    }

    /// <summary>The upload validator needs an extension; attachments matched by content type alone get one.</summary>
    internal static string NormalizeFileName(string fileName, string? contentType)
    {
        var name = string.IsNullOrWhiteSpace(fileName) ? "attachment" : Path.GetFileName(fileName);
        if (!string.IsNullOrEmpty(Path.GetExtension(name)))
        {
            return name;
        }

        return (contentType ?? string.Empty).ToLowerInvariant() switch
        {
            "application/pdf" => name + ".pdf",
            "image/png" => name + ".png",
            "image/jpeg" or "image/jpg" => name + ".jpg",
            _ => name
        };
    }

    /// <summary>Mail clients send loose types (image/jpg, application/octet-stream); the upload validator expects canonical ones.</summary>
    internal static string NormalizeContentType(string fileName, string? contentType) => Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        _ => string.Equals(contentType, "image/jpg", StringComparison.OrdinalIgnoreCase) ? "image/jpeg"
            : string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType
    };
}

/// <summary>Runs the email intake scheduler every <see cref="EmailIntakeOptions.TickSeconds"/>.</summary>
public sealed class EmailIntakeSourcePollingHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly EmailIntakeOptions _options;
    private readonly ILogger<EmailIntakeSourcePollingHostedService> _logger;

    public EmailIntakeSourcePollingHostedService(IServiceScopeFactory scopes, IOptions<EmailIntakeOptions> options, ILogger<EmailIntakeSourcePollingHostedService> logger)
    {
        _scopes = scopes;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, _options.TickSeconds)));
        do
        {
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<EmailIntakeScheduler>().RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Email intake pass failed; it will run again at the next interval.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public static class EmailIntakeApplicationRegistration
{
    /// <summary>Application services for S-009C. Infrastructure supplies repositories, state, sign-in and connectors.</summary>
    public static IServiceCollection AddEmailIntakeApplication(this IServiceCollection services)
    {
        services.AddOptions<EmailIntakeOptions>().BindConfiguration(EmailIntakeOptions.SectionName);
        services.AddSingleton<IPostConfigureOptions<EmailIntakeOptions>, PublicUrlDefaults>();
        services.AddSingleton<MailboxConnectorResolver>();
        services.AddSingleton<IEmailDocumentIngestor, MediatorEmailDocumentIngestor>();
        services.AddScoped<EmailSourceService>();
        services.AddScoped<MailboxOAuthService>();
        services.AddScoped<EmailIntakeProcessor>();
        services.AddScoped<EmailIntakeScheduler>();
        services.AddHostedService<EmailIntakeHostedService>();
        services.AddHostedService<EmailIntakeSourcePollingHostedService>();
        global::BoldIdp.Application.FolderIntake.FolderIntakeApplicationRegistration.AddFolderIntakeApplication(services);
        global::BoldIdp.Application.SftpIntake.SftpIntakeApplicationRegistration.AddSftpIntakeApplication(services);
        return services;
    }
}
