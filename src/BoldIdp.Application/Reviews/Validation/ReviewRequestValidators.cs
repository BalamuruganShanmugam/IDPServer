using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain.Reviews;
using FluentValidation;
using FluentValidation.Results;

namespace BoldIdp.Application.Reviews.Validation;

/// <summary>Request constraints of S-004R §2.11. Violations are 400; business rules (422) are enforced by handlers.</summary>
public static class ReviewLimits
{
    public const int MaxPageSize = 100;
    public const int MaxSearch = 200;
    public const int MaxNotes = 2000;
    public const int MaxReason = 100;
    public const int MaxFieldValue = 4000;
    public const int MaxModifiedFields = 500;
}

public static class ReviewValidation
{
    /// <summary>Throws a 400 carrying every violation when the result is invalid.</summary>
    public static void ThrowIfInvalid(ValidationResult result)
    {
        if (!result.IsValid)
        {
            throw new ReviewRequestValidationException(
                result.Errors.Select(e => new ValidationErrorDto(e.PropertyName, e.ErrorMessage, e.ErrorCode)).ToList());
        }
    }

    /// <summary>Copies the failures of a request validator onto the command validation context.</summary>
    public static void Forward<T>(ValidationResult result, ValidationContext<T> context)
    {
        foreach (var failure in result.Errors)
        {
            context.AddFailure(failure);
        }
    }

    internal static IRuleBuilderOptions<T, string?> MustBeRowVersion<T>(this IRuleBuilder<T, string?> rule) =>
        rule.NotEmpty().WithErrorCode("Required")
            .Must(v => ReviewRowVersion.TryDecode(v, out _)).WithMessage("rowVersion must be a base64 string.").WithErrorCode("InvalidRowVersion");

    internal static void ModifiedFieldRules<T>(this AbstractValidator<T> validator, Func<T, IReadOnlyList<ModifiedFieldDto>?> select)
    {
        validator.RuleFor(x => select(x)).Must(l => l is null || l.Count <= ReviewLimits.MaxModifiedFields)
            .WithName("modifiedFields").WithMessage($"At most {ReviewLimits.MaxModifiedFields} modified fields are allowed.").WithErrorCode("TooMany");
        validator.RuleFor(x => select(x)).Must(l => l is null || l.Select(f => f.FieldId).Distinct().Count() == l.Count)
            .WithName("modifiedFields").WithMessage("fieldId values must be unique.").WithErrorCode("DuplicateFieldId");
        validator.RuleForEach(x => select(x)).SetValidator(new ModifiedFieldValidator()).OverridePropertyName("modifiedFields");
    }

    internal static void NotesRule<T>(this AbstractValidator<T> validator, Func<T, string?> select) =>
        validator.RuleFor(x => select(x)).MaximumLength(ReviewLimits.MaxNotes).WithName("notes").WithErrorCode("TooLong");
}

public sealed class ModifiedFieldValidator : AbstractValidator<ModifiedFieldDto>
{
    public ModifiedFieldValidator()
    {
        RuleFor(x => x.FieldId).NotEmpty().WithName("fieldId").WithErrorCode("Required");
        RuleFor(x => x.FieldValue).MaximumLength(ReviewLimits.MaxFieldValue).WithName("fieldValue").WithErrorCode("TooLong");
        RuleFor(x => x.Action).Must(a => a is null || Enum.IsDefined(a.Value)).WithName("action").WithMessage("action must be Validate or Correct.").WithErrorCode("InvalidValue");
        RuleFor(x => x.FieldValue).NotNull().When(x => x.Action != ReviewFieldAction.Validate)
            .WithName("fieldValue").WithMessage("fieldValue is required unless action is Validate. Send an empty string to clear a field.").WithErrorCode("Required");
        When(x => !LocationMetadataRules.IsEmpty(x.LocationMetadata), () =>
        {
            RuleFor(x => x.LocationMetadata!.PageNumber).GreaterThanOrEqualTo(1).WithName("locationMetadata.pageNumber").WithErrorCode("OutOfRange");
            RuleFor(x => x.LocationMetadata!.X).GreaterThanOrEqualTo(0).WithName("locationMetadata.x").WithErrorCode("OutOfRange");
            RuleFor(x => x.LocationMetadata!.Y).GreaterThanOrEqualTo(0).WithName("locationMetadata.y").WithErrorCode("OutOfRange");
            RuleFor(x => x.LocationMetadata!.Width).GreaterThan(0).WithName("locationMetadata.width").WithErrorCode("OutOfRange");
            RuleFor(x => x.LocationMetadata!.Height).GreaterThan(0).WithName("locationMetadata.height").WithErrorCode("OutOfRange");
        });
    }
}

public sealed class SaveReviewDraftRequestValidator : AbstractValidator<SaveReviewDraftRequest>
{
    public SaveReviewDraftRequestValidator()
    {
        this.ModifiedFieldRules(x => x.ModifiedFields);
        this.NotesRule(x => x.Notes);
        RuleFor(x => x.RowVersion).MustBeRowVersion().WithName("rowVersion");
        RuleFor(x => x.RowOperations).Must(l => l is null || l.Count <= 50)
            .WithName("rowOperations").WithMessage("At most 50 row operations are allowed.").WithErrorCode("TooMany");
        RuleForEach(x => x.RowOperations).ChildRules(op =>
        {
            op.RuleFor(o => o.Operation).Must(o => o is "Add" or "Delete").WithName("rowOperations").WithMessage("operation must be Add or Delete.").WithErrorCode("InvalidValue");
            op.RuleFor(o => o.TablePath).NotEmpty().MaximumLength(300).WithName("rowOperations").WithErrorCode("Required");
            op.RuleFor(o => o.RowIndex).Must((o, i) => o.Operation != "Delete" || i is > 0).WithName("rowOperations").WithMessage("rowIndex is required to delete a row.").WithErrorCode("Required");
        });
    }
}

public sealed class ApproveReviewRequestValidator : AbstractValidator<ApproveReviewRequest>
{
    public ApproveReviewRequestValidator()
    {
        this.ModifiedFieldRules(x => x.ModifiedFields);
        this.NotesRule(x => x.Notes);
        RuleFor(x => x.RowVersion).MustBeRowVersion().WithName("rowVersion");
        RuleFor(x => x.OverrideReason).MaximumLength(ReviewLimits.MaxNotes).WithErrorCode("TooLong").WithName("overrideReason");
    }
}

public sealed class RejectReviewRequestValidator : AbstractValidator<RejectReviewRequest>
{
    public RejectReviewRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().WithErrorCode("Required").MaximumLength(ReviewLimits.MaxReason).WithErrorCode("TooLong").WithName("reason");
        // Comments are optional: the reject dialog asks only for a reason.
        RuleFor(x => x.Notes).MaximumLength(ReviewLimits.MaxNotes).WithErrorCode("TooLong").WithName("notes");
        RuleFor(x => x.RowVersion).MustBeRowVersion().WithName("rowVersion");
    }
}

public sealed class AssignReviewRequestValidator : AbstractValidator<AssignReviewRequest>
{
    public AssignReviewRequestValidator()
    {
        RuleFor(x => x.ReviewerId).NotEmpty().WithName("reviewerId").WithErrorCode("Required");
        this.NotesRule(x => x.Notes);
        RuleFor(x => x.RowVersion).MustBeRowVersion().WithName("rowVersion");
    }
}

public sealed class ReassignReviewRequestValidator : AbstractValidator<ReassignReviewRequest>
{
    public ReassignReviewRequestValidator()
    {
        RuleFor(x => x.ToReviewerId).NotEmpty().WithName("toReviewerId").WithErrorCode("Required");
        RuleFor(x => x.Reason).NotEmpty().WithErrorCode("Required").MaximumLength(ReviewLimits.MaxReason).WithErrorCode("TooLong").WithName("reason");
        this.NotesRule(x => x.Notes);
        RuleFor(x => x.RowVersion).MustBeRowVersion().WithName("rowVersion");
    }
}

public sealed class ReviewPagingParametersValidator : AbstractValidator<ReviewPagingParameters>
{
    public ReviewPagingParametersValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1).WithName("page").WithErrorCode("OutOfRange");
        RuleFor(x => x.PageSize).InclusiveBetween(1, ReviewLimits.MaxPageSize).WithName("pageSize").WithErrorCode("OutOfRange");
        RuleFor(x => x.Search).MaximumLength(ReviewLimits.MaxSearch).WithName("search").WithErrorCode("TooLong");
    }
}
