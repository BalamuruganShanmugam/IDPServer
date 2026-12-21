using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Drafts;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using BoldIdp.Domain.SchemaPackages;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews;

/// <summary>Reviewers add and delete table rows in a draft; rows stay pinned to their number so deleting one never renumbers the rest.</summary>
public sealed class ReviewRowEditTests
{
    private static SchemaPackage Package() => new BoldIdp.Application.SchemaPackages.SystemSchemaPackageLibrary().FindByDocumentType("Invoice")!;

    private static string Column(string name) => ReviewFieldStructure.TableColumns(Package().Schema, "LineItems")!.First(c => c.EndsWith("." + name, StringComparison.Ordinal));

    private static (Review Review, DocumentExtractionField[] Cells) ThreeRows()
    {
        var cells = new[] { "a", "b", "c" }.Select(v => Field(Column("Description"), v, 0.9m, FieldValidationStatus.Validated)).ToArray();
        return (InReview(cells), cells);
    }

    private static List<(string Value, int? Row)> Rows(Review review)
    {
        var effective = review.GetEffectiveFields();
        var placed = ReviewFieldStructure.Place(effective.Select(f => f.FieldName).ToList(), Package().Schema);
        return effective.Select((f, i) => (f.FieldValue, placed[i].RowIndex)).ToList();
    }

    private static void Save(Review review, params RowOperationDto[] ops) =>
        review.SaveDraft(UserA, [], null, LockDuration, Now, rows: ReviewRowEditor.Build(review.GetEffectiveFields(), Package().Schema, ops, Now));

    [Fact]
    public void Deleting_A_Row_Keeps_The_Numbers_Of_The_Rows_After_It()
    {
        var (review, _) = ThreeRows();
        Save(review, new RowOperationDto("Delete", "LineItems", 2));
        Assert.Equal([("a", (int?)1), ("c", 3)], Rows(review));
    }

    [Fact]
    public void Adding_A_Row_Gives_Every_Column_An_Empty_Cell_After_The_Last_Row()
    {
        var (review, _) = ThreeRows();
        Save(review, new RowOperationDto("Add", "LineItems"));
        var columns = ReviewFieldStructure.TableColumns(Package().Schema, "LineItems")!;
        Assert.Equal(columns.Count, review.GetEffectiveFields().Count(f => Rows(review).Count > 0 && f.FieldValue == "" && f.Source == "Reviewer"));
        Assert.All(Rows(review).Where(r => r.Value == ""), r => Assert.Equal(4, r.Row));
    }

    [Fact]
    public void A_Row_Can_Be_Added_To_A_Table_With_No_Rows_And_Its_Cells_Can_Be_Edited()
    {
        var review = InReview(Field("InvoiceNumber", "1", 0.9m, FieldValidationStatus.Validated));
        Save(review, new RowOperationDto("Add", "LineItems"));
        var cell = review.DraftData!.Added.First(f => f.FieldName.StartsWith(Column("Description")));
        review.SaveDraft(UserA, [new FieldChange(cell.Id, "widget")], null, LockDuration, Now);
        Assert.Contains(Rows(review), r => r.Value == "widget" && r.Row == 1);
    }

    [Fact]
    public void A_Row_Added_And_Then_Deleted_Leaves_No_Trace()
    {
        var (review, _) = ThreeRows();
        Save(review, new RowOperationDto("Add", "LineItems"));
        Save(review, new RowOperationDto("Delete", "LineItems", 4));
        Assert.Empty(review.DraftData!.Added);
        Assert.Equal(3, review.GetEffectiveFields().Count);
    }

    [Fact]
    public void Deleting_A_Row_That_Does_Not_Exist_Is_Rejected()
    {
        var (review, _) = ThreeRows();
        Assert.Throws<ReviewDomainException>(() => ReviewRowEditor.Build(review.GetEffectiveFields(), Package().Schema, [new RowOperationDto("Delete", "LineItems", 9)], Now));
        Assert.Throws<ReviewDomainException>(() => ReviewRowEditor.Build(review.GetEffectiveFields(), Package().Schema, [new RowOperationDto("Add", "Nope")], Now));
    }

    [Fact]
    public void Added_Cells_Are_In_Scope_So_The_New_Row_Is_Shown()
    {
        var (review, _) = ThreeRows();
        Save(review, new RowOperationDto("Add", "LineItems"));
        var scope = ReviewScope.Resolve(Package(), review.GetEffectiveFields(), review.OriginalFields)!;
        Assert.All(review.DraftData!.Added, f => Assert.Contains(f.Id, scope.Visible));
    }

    [Fact]
    public void Adding_A_Row_To_An_Empty_Table_Keeps_Zero_Confidence()
    {
        var review = InReview(Field("InvoiceNumber", "1", 0.9m, FieldValidationStatus.Validated));
        Save(review, new RowOperationDto("Add", "LineItems"));
        Assert.All(review.DraftData!.Added, f => Assert.Equal(0m, f.Confidence));
    }
}
