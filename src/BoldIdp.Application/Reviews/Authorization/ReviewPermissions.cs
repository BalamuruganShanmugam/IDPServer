namespace BoldIdp.Application.Reviews.Authorization;

/// <summary>Review permissions (S-004R §10). Carried in the "permission" claim; policy name equals the permission.</summary>
public static class ReviewPermissions
{
    public const string ClaimType = "permission";

    public const string Read = "Review.Read";
    public const string Work = "Review.Work";
    public const string Assign = "Review.Assign";
    public const string Manage = "Review.Manage";
    public const string ForceUnlock = "Review.ForceUnlock";
    public const string AuditRead = "Review.Audit.Read";

    /// <summary>Approve a review although error-severity validation rules fail (reason required, audited).</summary>
    public const string Override = "Review.Override";

    public static IReadOnlyList<string> All { get; } = new[] { Read, Work, Assign, Manage, ForceUnlock, AuditRead, Override };
}

/// <summary>
/// Permission required to call each operation (S-004R §2, §10). Keys are the OpenAPI operationIds (§2.11).
/// Additional rules (assignment ownership, force unlock, locked reassign) are enforced by handlers in later packages.
/// </summary>
public static class ReviewEndpointPermissions
{
    public static IReadOnlyDictionary<string, string> Required { get; } = new Dictionary<string, string>
    {
        ["getReviewQueue"] = ReviewPermissions.Read,
        ["getReviewWorkspace"] = ReviewPermissions.Read,
        ["getReviewStats"] = ReviewPermissions.Read,
        ["acquireReviewLock"] = ReviewPermissions.Work,
        ["releaseReviewLock"] = ReviewPermissions.Work,
        ["saveReviewDraft"] = ReviewPermissions.Work,
        ["approveReview"] = ReviewPermissions.Work,
        ["rejectReview"] = ReviewPermissions.Work,
        ["validateReview"] = ReviewPermissions.Work,
        ["assignReview"] = ReviewPermissions.Assign,
        ["reassignReview"] = ReviewPermissions.Assign,
        ["getAssignableReviewers"] = ReviewPermissions.Assign,
        ["getReviewAudit"] = ReviewPermissions.AuditRead
    };
}
