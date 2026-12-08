using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Reviews.Workspace;

/// <summary>
/// The single rule check for a review's values, shared by the workspace, draft validation and approval so what a reviewer sees is what approval enforces.
/// Candidates that lost to a single-value field's best value are never checked.
/// </summary>
public static class ReviewRuleCheck
{
    public static IReadOnlyList<ApprovalRuleIssue> Issues(SchemaPackage package, IReadOnlyList<DocumentExtractionField> effective, IReadOnlyList<DocumentExtractionField> originals)
    {
        var losing = BestValue.LosingIds(originals, package.Schema);
        var fields = effective.Where(f => !losing.Contains(f.Id)).ToList();
        var inputs = fields.Select(f => new BoldIdp.Application.SchemaPackages.ValidationFieldInput(f.FieldName, f.FieldValue, f.Confidence)).ToArray();
        return BoldIdp.Application.SchemaPackages.ValidationRuleEngine.Evaluate(package.ValidationRules, inputs, package.Schema)
            .Select(v => new ApprovalRuleIssue(v.FieldName, v.RuleId, v.Code, v.Severity.ToString().ToLowerInvariant(), v.Message))
            .ToList();
    }

    /// <summary>True when the review was approved through an override, so its rule failures were acknowledged and accepted.</summary>
    public static async Task<bool> OverriddenAsync(BoldIdp.Application.Abstractions.Repositories.IReviewAuditRepository? audit, Review review, CancellationToken cancellationToken)
    {
        if (audit is null || review.ApprovedData is null) return false;
        var history = await audit.GetAuditHistoryAsync(review.TenantId, review.Id, cancellationToken);
        return history.Any(a => a.EventType == nameof(ReviewApprovalOverridden));
    }
}
