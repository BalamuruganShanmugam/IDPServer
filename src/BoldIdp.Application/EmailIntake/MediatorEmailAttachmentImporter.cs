using BoldIdp.Application.Documents;
using BoldIdp.Contracts.Documents;
using MediatR;

namespace BoldIdp.Application.EmailIntake;

/// <summary>
/// Imports an attachment through the same upload command the Web upload uses,
/// so email documents get the same validation, storage, history and processing queue.
/// </summary>
public sealed class MediatorEmailAttachmentImporter : IEmailAttachmentImporter
{
    private readonly IMediator _mediator;

    public MediatorEmailAttachmentImporter(IMediator mediator)
    {
        _mediator = mediator;
    }

    public async Task<Guid> ImportAsync(string fileName, string contentType, byte[] content, string? documentType, CancellationToken cancellationToken = default)
    {
        var request = new UploadDocumentRequest
        {
            // TEMPORARY: single tenant, matches DocumentsController.Upload. Remove when SDK-015 Multi-Tenant Framework is implemented.
            TenantId = DefaultTenant.Id,
            FileName = fileName,
            ContentType = contentType,
            ContentBytes = content,
            SourceSystem = EmailIntakeConstants.SourceSystem,
            SourceDocumentType = documentType,
        };

        var response = await _mediator.Send(new UploadDocumentCommand(request), cancellationToken);
        return response.DocumentId;
    }
}
