using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Audit;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Locking;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using FluentValidation;
using MediatR;

namespace BoldIdp.Application.Reviews.Decisions;

/// <summary>One schema a reviewer can pick. <c>Score</c> is 0-100.</summary>
public sealed record ReviewSchemaCandidateDto(string SchemaName, string DocumentType, bool BuiltIn, decimal Score, bool Current);

/// <summary>
/// Why the schema of the document needs a person (ST-SCHSEL). <c>MustPick</c>: the review cannot be approved until a schema is picked.
/// <c>Candidates</c> are the enabled schemas that fit almost equally well; empty when there is nothing to choose from.
/// </summary>
public sealed record ReviewSchemaChoiceDto(string Reason, bool MustPick, IReadOnlyList<ReviewSchemaCandidateDto> Candidates);

/// <summary><c>Reprocessing</c>: another schema was picked, so this review was replaced and the document gets a fresh one.</summary>
public sealed record ChooseReviewSchemaResponse(Guid ReviewId, Guid DocumentId, string SchemaName, bool Reprocessing);

public sealed record ChooseReviewSchemaCommand(
    Guid TenantId,
    Guid UserId,
    Guid ReviewId,
    bool CanManage,
    string? SchemaName,
    string? RowVersion,
    Guid? CorrelationId = null,
    Guid? SessionId = null,
    long? LockGeneration = null) : IRequest<ChooseReviewSchemaResponse>, Authorization.IReviewScopedRequest
{
    public string ScopePermission => Authorization.ReviewPermissions.Work;
}

public sealed class ChooseReviewSchemaCommandValidator : AbstractValidator<ChooseReviewSchemaCommand>
{
    public ChooseReviewSchemaCommandValidator()
    {
        RuleFor(x => x.ReviewId).NotEmpty().OverridePropertyName("reviewId").WithErrorCode("Required");
        RuleFor(x => x.SchemaName).NotEmpty().OverridePropertyName("schemaName").WithErrorCode("Required");
        RuleFor(x => x.RowVersion).NotEmpty().OverridePropertyName("rowVersion").WithErrorCode("Required");
    }
}

/// <summary>The schemas a person may pick for a document, and whether a pick is still needed.</summary>
public static class SchemaChoice
{
    public const string PickFirst = "Two or more schemas fit this document almost equally well. Pick the schema before you approve.";

    public static bool MustPick(DocumentContext? document) => document?.ClassificationResult?.SchemaReview == SchemaReviewReason.PersonPicks;

    public static async Task<ReviewSchemaChoiceDto?> DescribeAsync(DocumentContext? document, ISchemaPackageRepository? packages, CancellationToken ct)
    {
        if (document?.ClassificationResult is not { SchemaReview: { } reason }) return null;
        var enabled = await EnabledAsync(packages, ct);
        var candidates = Close(document)
            .Where(c => enabled.ContainsKey(c.SchemaName))
            .Select(c => new ReviewSchemaCandidateDto(c.SchemaName, c.DocumentType, c.BuiltIn, ConfidenceScale.ToPercent(c.Score), IsCurrent(document, c)))
            .ToList();
        // With one schema left there is nothing to compare, but a needed pick must stay possible.
        var must = reason == SchemaReviewReason.PersonPicks;
        return new ReviewSchemaChoiceDto(reason.ToString(), must, must || candidates.Count > 1 ? candidates : []);
    }

    /// <summary>The candidates within the close margin of the best one.</summary>
    internal static IEnumerable<SchemaCandidate> Close(DocumentContext document)
    {
        var all = document.ClassificationResult?.SchemaCandidates ?? [];
        var best = all.Select(c => c.Score).DefaultIfEmpty().Max();
        return all.Where(c => best - c.Score < Processing.RuleBasedClassificationEngine.CloseMargin);
    }

    internal static bool IsCurrent(DocumentContext document, SchemaCandidate candidate) =>
        string.Equals(document.SchemaName, candidate.SchemaName, StringComparison.OrdinalIgnoreCase);

    internal static async Task<Dictionary<string, BoldIdp.Domain.SchemaPackages.SchemaPackage>> EnabledAsync(ISchemaPackageRepository? packages, CancellationToken ct) =>
        (packages is null ? [] : await packages.ListAsync(false, ct))
        .Where(r => r.Package.Enabled)
        .GroupBy(r => r.Package.SchemaName, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.First().Package, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// A person picks the schema of a document (ST-SCHSEL 9-11). The schema already used keeps the review; another one closes it as replaced
/// and the saved text is matched to the picked schema, which opens a fresh review.
/// </summary>
public sealed class ChooseReviewSchemaCommandHandler(ReviewLockService locks, IReviewRepository reviews, ReviewEventDrain drain,
    BoldIdp.Domain.IDocumentRepository documents, ISchemaPackageRepository packages, Identity.ITenantUserRepository? users = null)
    : IRequestHandler<ChooseReviewSchemaCommand, ChooseReviewSchemaResponse>
{
    public Task<ChooseReviewSchemaResponse> Handle(ChooseReviewSchemaCommand request, CancellationToken cancellationToken) =>
        locks.RunExclusiveAsync(request.TenantId, request.ReviewId, async (review, now) =>
        {
            ReviewConcurrencyGuard.EnsureRowVersion(review, request.RowVersion);
            review.EnsureCanWrite(request.UserId, now, requireInReview: true, "pick a schema for", request.CanManage, locks.ClaimFor(request.SessionId, request.LockGeneration));

            var document = await documents.GetByIdAsync(review.DocumentId, cancellationToken);
            var candidate = document is null ? null : SchemaChoice.Close(document)
                .FirstOrDefault(c => string.Equals(c.SchemaName, request.SchemaName!.Trim(), StringComparison.OrdinalIgnoreCase));
            if (candidate is null || !(await SchemaChoice.EnabledAsync(packages, cancellationToken)).TryGetValue(candidate.SchemaName, out var package))
            {
                throw new ReviewDomainException(ReviewFailureKind.Validation, "This schema cannot be picked for this document. Refresh the page and pick one of the schemas shown.");
            }

            var from = document!.SchemaName ?? string.Empty;
            var same = SchemaChoice.IsCurrent(document, candidate);
            if (!same)
            {
                review.CloseForSchemaPick($"A person picked the {package.SchemaName} schema instead of {from}. The saved text is matched to it again.", now);
                await reviews.UpdateAsync(review, cancellationToken);
            }

            // The review is closed first: if saving the document fails, the old choice stays and the person is asked again. The document is
            // saved before the event is published, so the re-match always sees the picked schema.
            var classification = document.ClassificationResult!;
            classification.SchemaReview = SchemaReviewReason.PickedByPerson;
            classification.MatchedSchema = package.SchemaName;
            classification.DocumentType = candidate.DocumentType;
            classification.ConfidenceScore = classification.ClassificationConfidence = candidate.Score;
            document.MatchedSchema = package.SchemaName;
            document.DocumentType = candidate.DocumentType;
            document.ClassificationConfidence = candidate.Score;
            document.SchemaName = package.SchemaName;
            document.SchemaVersion = package.Metadata.SchemaVersion.ToString();
            document.SchemaSource = package.SchemaSource.ToString();
            var user = users is null ? null : await users.GetAsync(request.TenantId, request.UserId, cancellationToken);
            document.AddAudit(HistoryEventTypes.SchemaPicked, user?.Name ?? request.UserId.ToString(), metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["fromSchema"] = from,
                ["schemaName"] = package.SchemaName,
                ["documentType"] = candidate.DocumentType,
                ["reviewId"] = review.Id.ToString()
            });
            await documents.UpsertAsync(document, cancellationToken);

            if (!same)
            {
                await drain.DrainAsync(review, ReviewCorrelation.Resolve(request.CorrelationId, BoldIdp.SharedKernel.CorrelationContext.Current), cancellationToken);
            }

            return new ChooseReviewSchemaResponse(review.Id, review.DocumentId, package.SchemaName, !same);
        }, cancellationToken);
}
