using BoldIdp.Application.Reviews.Audit;
using Xunit;

namespace BoldIdp.UnitTests.Reviews;

public class ReviewAuditQueryTests
{
    [Theory]
    [InlineData(0, 10, null, false)]
    [InlineData(1, 101, null, false)]
    [InlineData(1, 10, "nope", false)]
    [InlineData(1, 10, null, true)]
    [InlineData(2, 100, "a0f1d2c3-0000-4aaa-8bbb-111122223333", true)]
    public void Validator_Checks_Paging_And_FieldId(int page, int size, string? fieldId, bool valid)
    {
        var q = new GetReviewAuditQuery(Guid.NewGuid(), Guid.NewGuid(), page, size, null, fieldId);
        Assert.Equal(valid, new GetReviewAuditQueryValidator().Validate(q).IsValid);
    }
}
