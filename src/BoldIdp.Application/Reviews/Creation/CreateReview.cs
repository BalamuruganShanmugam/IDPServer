using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain.Reviews;
using FluentValidation;
using MediatR;

namespace BoldIdp.Application.Reviews.Creation;

public enum CreateReviewOutcome
{
    Created = 0,
    NoReviewRequired = 1,
    DuplicateActiveReview = 2
}

public sealed record CreateReviewResult(CreateReviewOutcome Outcome, Guid? ReviewId);

/// <summary>Internal command (S-004R §9.2); issued only by the extraction-completed subscriber. No HTTP endpoint exists.</summary>
public sealed record CreateReviewCommand(ExtractionCompletedEvent Event) : IRequest<CreateReviewResult>;

public sealed class CreateReviewCommandValidator : AbstractValidator<CreateReviewCommand>
{
    public CreateReviewCommandValidator()
    {
        RuleFor(x => x.Event).NotNull();
        When(x => x.Event is not null, () =>
        {
            RuleFor(x => x.Event.DocumentId).NotEmpty();
            RuleFor(x => x.Event.ExtractionId).NotEmpty();
            RuleFor(x => x.Event.DocumentType).NotEmpty();
            RuleFor(x => x.Event.ClassificationConfidence).InclusiveBetween(0m, 1m);
            RuleFor(x => x.Event.Fields).NotNull();
            RuleFor(x => x.Event.ValidationErrors).NotNull();
        });
    }
}

/// <summary>At most one active (NeedsReview/InReview) review per extraction result (S-004R §1.4 rule 3).</summary>
public sealed class DuplicateActiveReviewGuard
{
    private readonly IReviewRepository _reviews;

    public DuplicateActiveReviewGuard(IReviewRepository reviews) => _reviews = reviews;

    public Task<bool> HasActiveReviewAsync(Guid tenantId, Guid extractionId, CancellationToken cancellationToken) =>
        _reviews.HasActiveForExtractionAsync(tenantId, extractionId, cancellationToken);
}

public sealed class CreateReviewCommandHandler : IRequestHandler<CreateReviewCommand, CreateReviewResult>
{
    // Cuts down duplicate attempts inside one process. Across servers the database is the guard: a second active review for the
    // same extraction is refused by a unique index (DuplicateActiveReviewException), handled below.
    private static readonly SemaphoreSlim CreationGate = new(1, 1);

    private readonly IReviewRepository _reviews;
    private readonly IDocumentRepository _documents;
    private readonly IExtractionSchemaService _schemas;
    private readonly ITenantReviewConfigurationProvider _configuration;
    private readonly DuplicateActiveReviewGuard _guard;
    private readonly BoldIdp.Application.Reviews.Audit.ReviewEventDrain? _drain;
    private readonly BoldIdp.Application.SchemaPackages.ISchemaPackageRepository? _packages;
    private readonly BoldIdp.Application.SchemaPackages.IPackageVersionStore? _versions;

    public CreateReviewCommandHandler(
        IReviewRepository reviews,
        IDocumentRepository documents,
        IExtractionSchemaService schemas,
        ITenantReviewConfigurationProvider configuration,
        BoldIdp.Application.Reviews.Audit.ReviewEventDrain? drain = null,
        BoldIdp.Application.SchemaPackages.ISchemaPackageRepository? packages = null,
        BoldIdp.Application.SchemaPackages.IPackageVersionStore? versions = null)
    {
        _versions = versions;
        _packages = packages;
        _drain = drain;
        _reviews = reviews;
        _documents = documents;
        _schemas = schemas;
        _configuration = configuration;
        _guard = new DuplicateActiveReviewGuard(reviews);
    }

    public async Task<CreateReviewResult> Handle(CreateReviewCommand request, CancellationToken cancellationToken)
    {
        var e = request.Event with { TenantId = TenantGuard.EnsureTenant(request.Event.TenantId) };
        var schema = await _schemas.GetSchemaAsync(e.DocumentType, cancellationToken);
        var thresholds = await _configuration.GetAsync(e.TenantId, cancellationToken);
        // FR-7D.4: required fields come from the event's schema package, matched by placement rather than by name.
        var package = await BoldIdp.Application.Reviews.Workspace.ReviewScope.FindPackageAsync(_packages, e.SchemaName, cancellationToken);
        var evaluation = ReviewReasonEvaluator.Evaluate(e, schema, thresholds, package);
        if (!evaluation.RequiresReview)
        {
            return new CreateReviewResult(CreateReviewOutcome.NoReviewRequired, null);
        }

        var document = await _documents.GetAsync(e.DocumentId, cancellationToken);
        var documentName = document is not null && !string.IsNullOrWhiteSpace(document.FileName)
            ? document.FileName
            : e.DocumentId.ToString();

        await CreationGate.WaitAsync(cancellationToken);
        try
        {
            if (await _guard.HasActiveReviewAsync(e.TenantId, e.ExtractionId, cancellationToken))
            {
                return new CreateReviewResult(CreateReviewOutcome.DuplicateActiveReview, null);
            }

            var scope = BoldIdp.Application.Reviews.Workspace.ReviewScope.Resolve(package, evaluation.Fields, evaluation.Fields);
            var review = Review.Create(e.TenantId, e.DocumentId, e.ExtractionId, documentName, e.DocumentType, e.SchemaName, e.SchemaVersion,
                evaluation.Reasons, evaluation.Fields, DateTime.UtcNow, scope: scope);
            try
            {
                await _reviews.SaveAsync(review, cancellationToken);
                // REQ-2: pin the review to the package version it was created with.
                if (_versions is not null && package is not null)
                    await BoldIdp.Application.Reviews.Workspace.ReviewPackages.PinAsync(_versions, review, package, cancellationToken);
            }
            catch (DuplicateActiveReviewException)
            {
                return new CreateReviewResult(CreateReviewOutcome.DuplicateActiveReview, null);
            }

            if (_drain is not null)
            {
                await _drain.DrainAsync(review, e.DocumentId.ToString("D"), cancellationToken);
            }

            return new CreateReviewResult(CreateReviewOutcome.Created, review.Id);
        }
        finally
        {
            CreationGate.Release();
        }
    }
}

/// <summary>Consumes <see cref="ExtractionCompletedNotification"/> and issues <see cref="CreateReviewCommand"/> (S-004R §1.6).</summary>
public sealed class ExtractionCompletedSubscriber : INotificationHandler<ExtractionCompletedNotification>
{
    private readonly IMediator _mediator;

    public ExtractionCompletedSubscriber(IMediator mediator) => _mediator = mediator;

    public Task Handle(ExtractionCompletedNotification notification, CancellationToken cancellationToken) =>
        _mediator.Send(new CreateReviewCommand(notification.Event), cancellationToken);
}
