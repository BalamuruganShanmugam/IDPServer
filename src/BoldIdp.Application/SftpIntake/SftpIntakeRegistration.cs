using BoldIdp.Application.Documents;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Application.Integrations;
using BoldIdp.Contracts.Documents;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace BoldIdp.Application.SftpIntake;

/// <summary>Sends one file through <see cref="UploadDocumentCommand"/> with SourceSystem "Sftp" — the same path as a manual upload.</summary>
public sealed class MediatorSftpDocumentIngestor : ISftpDocumentIngestor
{
    public const string SourceSystem = "Sftp";

    private readonly IServiceScopeFactory _scopes;

    public MediatorSftpDocumentIngestor(IServiceScopeFactory scopes) => _scopes = scopes;

    public async Task<Guid> IngestAsync(Guid tenantId, string fileName, byte[] content, CancellationToken cancellationToken = default)
    {
        using var scope = _scopes.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var response = await mediator.Send(new UploadDocumentCommand(new UploadDocumentRequest
        {
            TenantId = tenantId,
            FileName = fileName,
            ContentType = MediatorEmailDocumentIngestor.NormalizeContentType(fileName, null),
            ContentBytes = content,
            SourceSystem = SourceSystem
        }), cancellationToken);
        return response.DocumentId;
    }
}

public static class SftpIntakeApplicationRegistration
{
    /// <summary>Application services for S-009F. Infrastructure supplies the SSH connector, secret protector, source store and ledger.</summary>
    public static IServiceCollection AddSftpIntakeApplication(this IServiceCollection services)
    {
        services.AddOptions<SftpIntakeOptions>().BindConfiguration(SftpIntakeOptions.SectionName);
        services.AddOptions<SftpHostOptions>().BindConfiguration(SftpHostOptions.SectionName)
            .Validate(o => SftpHostPolicy.FirstError(o) is null, "Sftp:AllowedPrivateServers must list servers as name:port, for example sftp.company.local:22.")
            .ValidateOnStart();
        services.AddSingleton<SftpHostPolicy>();
        services.AddSingleton<ISftpDocumentIngestor, MediatorSftpDocumentIngestor>();
        services.AddScoped<SftpSourceService>();
        services.AddScoped<SftpIntakeProcessor>();
        services.AddScoped<SftpIntakeScheduler>();
        services.AddHostedService<SftpIntakeHostedService>();
        return services;
    }
}
