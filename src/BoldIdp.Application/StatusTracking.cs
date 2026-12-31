using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.DTOs;
using BoldIdp.Domain.Documents;
using BoldIdp.Domain.Processing;
using FluentValidation;
using MediatR;

namespace BoldIdp.Application.StatusTracking;

public sealed record GetDocumentStatusTrackingQuery(Guid DocumentId) : IRequest<DocumentStatusDto?>, BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Identity.PermissionScopes.Any;
}

public sealed record GetProcessingJobProgressQuery(Guid JobId) : IRequest<ProcessingJobProgressDto?>;

public sealed class GetDocumentStatusTrackingQueryValidator : AbstractValidator<GetDocumentStatusTrackingQuery>
{
    public GetDocumentStatusTrackingQueryValidator()
    {
        RuleFor(x => x.DocumentId).NotEmpty();
    }
}

public sealed class GetProcessingJobProgressQueryValidator : AbstractValidator<GetProcessingJobProgressQuery>
{
    public GetProcessingJobProgressQueryValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
    }
}

public sealed class GetDocumentStatusTrackingQueryHandler : IRequestHandler<GetDocumentStatusTrackingQuery, DocumentStatusDto?>
{
    private readonly IDocumentRepository _documentRepository;
    private readonly BoldIdp.Domain.IDocumentRepository _documents;

    public GetDocumentStatusTrackingQueryHandler(IDocumentRepository documentRepository, BoldIdp.Domain.IDocumentRepository documents)
    {
        _documentRepository = documentRepository;
        _documents = documents;
    }

    public async Task<DocumentStatusDto?> Handle(GetDocumentStatusTrackingQuery request, CancellationToken cancellationToken)
    {
        var document = await _documentRepository.GetAsync(request.DocumentId, cancellationToken);
        if (document is null)
        {
            return null;
        }

        // Only processing writes the tracked record. A review, a reprocess request and a delete change the document itself, so the document decides.
        var current = await _documents.GetByIdAsync(request.DocumentId, cancellationToken);
        if (current is null)
        {
            return null;
        }

        if (!string.Equals(document.Status, current.Status.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return new DocumentStatusDto
            {
                DocumentId = current.Id,
                Status = current.Status.ToString(),
                CurrentStage = current.CurrentStage.ToString(),
                Progress = current.Progress,
                LastUpdated = current.UpdatedAtUtc
            };
        }

        return new DocumentStatusDto
        {
            DocumentId = document.Id,
            Status = document.Status,
            CurrentStage = document.CurrentStage,
            Progress = document.Progress,
            LastUpdated = document.UpdatedAtUtc
        };
    }
}

public sealed class GetProcessingJobProgressQueryHandler : IRequestHandler<GetProcessingJobProgressQuery, ProcessingJobProgressDto?>
{
    private readonly IProcessingJobRepository _processingJobRepository;
    private readonly IDocumentRepository _documentRepository;
    private readonly BoldIdp.Domain.IDocumentRepository? _contexts;
    private readonly BoldIdp.Application.Identity.ICallerSchemaScope? _scope;

    public GetProcessingJobProgressQueryHandler(
        IProcessingJobRepository processingJobRepository,
        IDocumentRepository documentRepository,
        BoldIdp.Domain.IDocumentRepository? contexts = null,
        BoldIdp.Application.Identity.ICallerSchemaScope? scope = null)
    {
        _contexts = contexts;
        _scope = scope;
        _processingJobRepository = processingJobRepository;
        _documentRepository = documentRepository;
    }

    public async Task<ProcessingJobProgressDto?> Handle(GetProcessingJobProgressQuery request, CancellationToken cancellationToken)
    {
        var job = await _processingJobRepository.GetAsync(request.JobId, cancellationToken);
        if (job is null)
        {
            return null;
        }

        var document = await _documentRepository.GetAsync(job.DocumentId, cancellationToken);
        if (document is null)
        {
            return null;
        }

        // A job is addressed by its own id, so its document's schema is checked here instead of by the scope behavior (D-06).
        if (_contexts is not null && await _contexts.GetByIdAsync(job.DocumentId, cancellationToken) is { } context
            && !BoldIdp.Application.Documents.DocumentScope.Covers(await BoldIdp.Application.Documents.DocumentScope.ForCallerAsync(_scope, cancellationToken), context))
        {
            return null;
        }

        return new ProcessingJobProgressDto
        {
            JobId = job.JobId,
            DocumentId = job.DocumentId,
            Status = job.Status,
            CurrentStage = job.CurrentStage,
            Progress = job.Progress,
            CreatedAtUtc = job.CreatedAtUtc,
            LastUpdatedUtc = document.UpdatedAtUtc
        };
    }
}
