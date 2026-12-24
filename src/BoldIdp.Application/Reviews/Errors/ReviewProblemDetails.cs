using System.Text.Json;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Domain.Reviews;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace BoldIdp.Application.Reviews.Errors;

/// <summary>
/// RFC 9457 problem (S-004R §2.11). Problem-specific members (<c>lockedBy</c>, <c>expiresAt</c>, <c>currentStatus</c>)
/// are serialized at the top level through <see cref="ProblemDetails.Extensions"/>, as in the spec's 423 example.
/// </summary>
public sealed class ReviewProblemDetails : ProblemDetails
{
    public string? CorrelationId { get; set; }

    /// <summary>400/422 only.</summary>
    public IReadOnlyList<ValidationErrorDto>? Errors { get; set; }
}

public static class ReviewProblemMapper
{
    public const string TypeBase = "https://api.example.com/problems/";

    public static ReviewProblemDetails Map(Exception exception, string instance, string? correlationId)
    {
        switch (exception)
        {
            case ReviewNotFoundException e:
                return Build(404, "not-found", "Not Found", e.Message, instance, correlationId);
            case ReviewUnauthorizedException e:
                return Build(401, "unauthorized", "Unauthorized", e.Message, instance, correlationId);
            case ReviewForbiddenException e:
                return Build(403, "forbidden", "Forbidden", e.Message, instance, correlationId);
            case ReviewConcurrencyException e:
                return Build(409, "state-conflict", "State Conflict", e.Message, instance, correlationId);
            case ReviewRequestValidationException e:
                return Build(400, "validation-error", "Validation Error", e.Message, instance, correlationId, e.Errors);
            case FluentValidation.ValidationException e:
                return Build(400, "validation-error", "Validation Error", "The request is invalid.", instance, correlationId,
                    e.Errors.Select(x => new ValidationErrorDto(x.PropertyName, x.ErrorMessage, x.ErrorCode)).ToList());
            case JsonException:
            case BadHttpRequestException:
                return Build(400, "validation-error", "Validation Error", "The request body is malformed or contains unknown properties.", instance, correlationId);
            case ReviewUnprocessableException e:
                return Build(422, "unprocessable-entity", "Unprocessable Entity", e.Message, instance, correlationId, e.Errors);
            case BoldIdp.Application.Reviews.Audit.AuditIntegrityException e:
                return Build(500, "audit-integrity-failure", "Audit Integrity Failure", e.Message, instance, correlationId);
            case ReviewDomainException e:
                return MapDomain(e, instance, correlationId);
            default:
                return Build(500, "internal-error", "Internal Server Error", "An unexpected error occurred.", instance, correlationId);
        }
    }

    private static ReviewProblemDetails MapDomain(ReviewDomainException e, string instance, string? correlationId)
    {
        switch (e.Kind)
        {
            case ReviewFailureKind.InvalidTransition:
                return Build(409, "state-conflict", "State Conflict", e.Message, instance, correlationId);
            case ReviewFailureKind.LockNotHeld:
                var locked = Build(423, "review-locked", "Review Locked", e.Message, instance, correlationId);
                if (e.LockedBy is { } by)
                {
                    locked.Extensions["lockedBy"] = by;
                }

                if (e.LockedByName is { } byName)
                {
                    locked.Extensions["lockedByName"] = byName;
                }

                if (e.LockReason is { } lockReason)
                {
                    locked.Extensions["reason"] = lockReason;
                }

                if (e.LockExpiresAt is { } until)
                {
                    locked.Extensions["expiresAt"] = DateTime.SpecifyKind(until, DateTimeKind.Utc);
                }

                return locked;
            case ReviewFailureKind.Validation:
                var invalid = Build(422, "unprocessable-entity", "Unprocessable Entity", e.Message, instance, correlationId,
                    e.UnresolvedFields.Select(f => new ValidationErrorDto($"fields[{f.FieldName}]", ApprovalBlocker.Message(f), "MissingRequiredField"))
                        .Concat(e.InvalidFields.Select(f => new ValidationErrorDto($"fields[{f.FieldName}]", f.Message, "NotANumber"))).ToList());
                if (e.UnresolvedFields.Count > 0)
                {
                    // Machine-readable reason for an approval blocked by unresolved fields; status and error list are unchanged.
                    invalid.Extensions["code"] = "ReviewIncomplete";
                    // The same blocker facts the workspace approval block reports, so a client reads both the same way.
                    invalid.Extensions["blockers"] = e.UnresolvedFields
                        .Select(f => new { fieldName = f.FieldName, reason = ApprovalBlocker.Reason(f), required = f.Required })
                        .ToList();
                }

                if (e.RuleIssues.Count > 0)
                {
                    invalid.Extensions["code"] = "ValidationRulesFailed";
                    invalid.Extensions["ruleIssues"] = e.RuleIssues
                        .Select(i => new { fieldName = i.FieldName, ruleId = i.RuleId, code = i.Code, severity = i.Severity, message = i.Message })
                        .ToList();
                }

                return invalid;
            case ReviewFailureKind.Forbidden:
                return Build(403, "forbidden", "Forbidden", e.Message, instance, correlationId);
            default:
                return Build(500, "internal-error", "Internal Server Error", "An unexpected error occurred.", instance, correlationId);
        }
    }

    private static ReviewProblemDetails Build(int status, string type, string title, string detail, string instance, string? correlationId, IReadOnlyList<ValidationErrorDto>? errors = null) => new()
    {
        Type = TypeBase + type,
        Title = title,
        Status = status,
        Detail = detail,
        Instance = instance,
        CorrelationId = correlationId,
        Errors = errors
    };
}
