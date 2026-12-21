using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;

namespace BoldIdp.UnitTests.Reviews;

internal static class ReviewTestSupport
{
    public static readonly DateTime Now = new(2026, 10, 22, 11, 0, 0, DateTimeKind.Utc);
    public static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);
    public static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid UserA = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
    public static readonly Guid UserB = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");

    public static DocumentExtractionField Field(string name, string value, decimal confidence, FieldValidationStatus status) => new()
    {
        Id = Guid.NewGuid(),
        FieldName = name,
        FieldValue = value,
        Confidence = confidence,
        PageNumber = 1,
        Source = "SmartExtractor",
        ValidationStatus = status.ToString(),
        LocationMetadata = value.Length == 0 ? null : "{\"PageNumber\":1,\"X\":1,\"Y\":2,\"Width\":3,\"Height\":4}"
    };

    public static Review NewReview(params DocumentExtractionField[] fields)
    {
        if (fields.Length == 0)
        {
            fields = new[]
            {
                Field("InvoiceNumber", "INV-1", 0.62m, FieldValidationStatus.NeedsReview),
                Field("VendorName", "ACME", 0.95m, FieldValidationStatus.Validated),
                Field("DueDate", "", 0m, FieldValidationStatus.Missing)
            };
        }

        return Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "Invoice.pdf", "Invoice",
            new[] { ReviewReason.LowConfidence }, fields, Now);
    }

    /// <summary>Review in InReview with UserA holding the lock.</summary>
    public static Review InReview(params DocumentExtractionField[] fields)
    {
        var review = NewReview(fields);
        // Opening a review no longer assigns the opener (Phase 1), so the tests that rely on UserA being the assignee assign explicitly.
        review.Assign(UserA, UserA, Now);
        review.AcquireLock(UserA, LockDuration, Now);
        review.ClearDomainEvents();
        return review;
    }

    /// <summary>Resolves every non-validated field so the review is approvable.</summary>
    public static FieldChange[] ResolveAll(Review review) => review.OriginalFields
        .Where(f => ReviewSummaryCalculator.ParseStatus(f.ValidationStatus) != FieldValidationStatus.Validated)
        .Select(f => new FieldChange(f.Id, f.FieldValue.Length == 0 ? "filled" : f.FieldValue))
        .ToArray();
}
