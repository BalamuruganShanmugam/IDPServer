using BoldIdp.Application.Documents;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Contracts.Documents;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace BoldIdp.Application.FolderIntake;

/// <summary>Sends one file through <see cref="UploadDocumentCommand"/> with SourceSystem "Folder" — the same path as a manual upload.</summary>
public sealed class MediatorFolderDocumentIngestor : IFolderDocumentIngestor
{
    public const string SourceSystem = "Folder";

    private readonly IServiceScopeFactory _scopes;

    public MediatorFolderDocumentIngestor(IServiceScopeFactory scopes) => _scopes = scopes;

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

public static class FolderIntakeApplicationRegistration
{
    /// <summary>Application services for S-009D. Infrastructure supplies the file system and the folder repository.</summary>
    public static IServiceCollection AddFolderIntakeApplication(this IServiceCollection services)
    {
        services.AddOptions<FolderIntakeOptions>().BindConfiguration(FolderIntakeOptions.SectionName);
        services.AddSingleton<IFolderDocumentIngestor, MediatorFolderDocumentIngestor>();
        services.AddScoped<FolderSourceService>();
        services.AddScoped<FolderIntakeProcessor>();
        services.AddScoped<FolderIntakeScheduler>();
        services.AddHostedService<FolderIntakeHostedService>();
        return services;
    }
}
