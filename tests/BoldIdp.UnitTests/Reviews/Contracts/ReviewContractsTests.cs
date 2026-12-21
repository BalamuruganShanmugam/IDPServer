using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Errors;
using BoldIdp.Application.Reviews.Validation;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Reviews.Contracts;

public sealed class ReviewAuthorizationTests
{
    private static readonly string[] Seven = { "Review.Read", "Review.Work", "Review.Assign", "Review.Manage", "Review.ForceUnlock", "Review.Audit.Read", "Review.Override" };

    private static async Task<AuthorizationPolicy> PolicyAsync(string name)
    {
        var services = new ServiceCollection().AddLogging().AddAuthorization(o => o.AddReviewPolicies()).BuildServiceProvider();
        return (await services.GetRequiredService<IAuthorizationPolicyProvider>().GetPolicyAsync(name))!;
    }

    [Fact]
    public void Registry_Has_Exactly_The_Seven_Permissions() => Assert.Equal(Seven, ReviewPermissions.All);

    [Theory]
    [InlineData("Review.Read")]
    [InlineData("Review.Work")]
    [InlineData("Review.Assign")]
    [InlineData("Review.Manage")]
    [InlineData("Review.ForceUnlock")]
    [InlineData("Review.Audit.Read")]
    [InlineData("Review.Override")]
    public async Task Policy_Registered_And_Requires_Its_Permission_Claim(string permission)
    {
        var services = new ServiceCollection().AddLogging().AddAuthorization(o => o.AddReviewPolicies()).BuildServiceProvider();
        var auth = services.GetRequiredService<IAuthorizationService>();
        var policy = await PolicyAsync(permission);

        ClaimsPrincipal User(params string[] perms) => new(new ClaimsIdentity(perms.Select(p => new Claim(ReviewPermissions.ClaimType, p)), "test"));

        Assert.True((await auth.AuthorizeAsync(User(permission), null, policy)).Succeeded);
        Assert.False((await auth.AuthorizeAsync(User(Seven.First(p => p != permission)), null, policy)).Succeeded);
        Assert.False((await auth.AuthorizeAsync(new ClaimsPrincipal(new ClaimsIdentity()), null, policy)).Succeeded);
    }

    [Fact]
    public async Task Matrix_Every_Operation_Maps_To_A_Registered_Policy()
    {
        Assert.Equal(13, ReviewEndpointPermissions.Required.Count);
        foreach (var (_, permission) in ReviewEndpointPermissions.Required)
        {
            Assert.Contains(permission, ReviewPermissions.All);
            Assert.NotNull(await PolicyAsync(permission));
        }
    }

    [Theory]
    [InlineData("getReviewQueue", "Review.Read")]
    [InlineData("getReviewWorkspace", "Review.Read")]
    [InlineData("getReviewStats", "Review.Read")]
    [InlineData("acquireReviewLock", "Review.Work")]
    [InlineData("releaseReviewLock", "Review.Work")]
    [InlineData("saveReviewDraft", "Review.Work")]
    [InlineData("approveReview", "Review.Work")]
    [InlineData("rejectReview", "Review.Work")]
    [InlineData("assignReview", "Review.Assign")]
    [InlineData("reassignReview", "Review.Assign")]
    [InlineData("getAssignableReviewers", "Review.Assign")]
    [InlineData("getReviewAudit", "Review.Audit.Read")]
    public void Matrix_Matches_Spec_Section_10(string operation, string permission) =>
        Assert.Equal(permission, ReviewEndpointPermissions.Required[operation]);
}

public sealed class ReviewTenantGuardTests
{
    private sealed class Reviewers : IReviewerRoleLookup
    {
        public HashSet<Guid> Set { get; } = new();
        public Task<bool> IsReviewerAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default) => Task.FromResult(Set.Contains(userId));
    }

    [Fact]
    public async Task Own_Tenant_Review_Is_Returned_Other_Tenant_Is_NotFound()
    {
        var repo = new InMemoryReviewRepository();
        var review = NewReview();
        await repo.SaveAsync(review);
        var guard = new ReviewTenantGuard(repo, new Reviewers());

        Assert.Same(review, await guard.GetReviewAsync(Tenant, review.Id));
        await Assert.ThrowsAsync<ReviewNotFoundException>(() => guard.GetReviewAsync(Guid.NewGuid(), review.Id));
        await Assert.ThrowsAsync<ReviewNotFoundException>(() => guard.GetReviewAsync(Tenant, Guid.NewGuid()));
    }

    [Fact]
    public async Task Assignment_Target_Must_Hold_Reviewer_Role()
    {
        var lookup = new Reviewers();
        lookup.Set.Add(UserA);
        var guard = new ReviewTenantGuard(new InMemoryReviewRepository(), lookup);

        await guard.EnsureAssignableReviewerAsync(Tenant, UserA, "reviewerId");
        var ex = await Assert.ThrowsAsync<ReviewUnprocessableException>(() => guard.EnsureAssignableReviewerAsync(Tenant, UserB, "reviewerId"));
        Assert.Equal("reviewerId", Assert.Single(ex.Errors).Field);
    }
}

public sealed class ReviewContractSerializationTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    [Fact]
    public void Enums_Serialize_By_Name() =>
        Assert.Equal("\"InReview\"", JsonSerializer.Serialize(ReviewStatus.InReview, Web));

    [Fact]
    public void Summary_Dto_Is_CamelCase_And_Mirrors_Domain_Summary()
    {
        var dto = ReviewSummaryDto.From(NewReview().GetSummary());
        var json = JsonSerializer.Serialize(dto, Web);
        Assert.Contains("\"totalFields\":3", json);
        Assert.Contains("\"overallConfidence\"", json);
        Assert.Contains("\"issueCount\"", json);
    }

    [Fact]
    public void ValidationError_Has_Field_Message_Code()
    {
        var json = JsonSerializer.Serialize(new ValidationErrorDto("f", "m", "c"), Web);
        Assert.Equal("{\"field\":\"f\",\"message\":\"m\",\"code\":\"c\"}", json);
    }

    [Fact]
    public void ModifiedField_Reuses_Single_LocationMetadata_Shape()
    {
        var json = "{\"fieldId\":\"" + Guid.NewGuid() + "\",\"fieldValue\":\"x\",\"locationMetadata\":{\"pageNumber\":1,\"x\":40,\"y\":30,\"width\":120,\"height\":16}}";
        var dto = JsonSerializer.Deserialize<ModifiedFieldDto>(json, Web)!;
        Assert.Equal(1, dto.LocationMetadata!.PageNumber);
        Assert.Equal(120, dto.LocationMetadata.Width);
        Assert.DoesNotContain("boundingBoxReference", JsonSerializer.Serialize(dto, Web), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RowVersion_Is_Base64_RoundTrip()
    {
        var bytes = new byte[] { 0, 0, 0, 0, 0, 0, 0x0B, 0x9E };
        Assert.True(ReviewRowVersion.TryDecode(ReviewRowVersion.Encode(bytes), out var back));
        Assert.Equal(bytes, back);
        Assert.False(ReviewRowVersion.TryDecode("not base64!", out _));
        Assert.False(ReviewRowVersion.TryDecode(null, out _));
    }

    [Fact]
    public void Unknown_Properties_Are_Rejected_On_Every_Post_Body()
    {
        const string extra = ",\"surprise\":1}";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SaveReviewDraftRequest>("{\"rowVersion\":\"AA==\"" + extra, Web));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ApproveReviewRequest>("{\"rowVersion\":\"AA==\"" + extra, Web));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RejectReviewRequest>("{\"reason\":\"r\"" + extra, Web));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AssignReviewRequest>("{\"reviewerId\":\"" + Guid.NewGuid() + "\"" + extra, Web));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ReassignReviewRequest>("{\"toReviewerId\":\"" + Guid.NewGuid() + "\"" + extra, Web));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ReviewLockRequest>("{" + extra.TrimStart(','), Web));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ModifiedFieldDto>("{\"fieldId\":\"" + Guid.NewGuid() + "\",\"boundingBoxReference\":\"x\"}", Web));
    }

    [Fact]
    public void CorrelationId_Prefers_Body_Then_Ambient_Then_Generates()
    {
        var id = Guid.NewGuid();
        Assert.Equal(id.ToString(), ReviewCorrelation.Resolve(id, "amb"));
        Assert.Equal("amb", ReviewCorrelation.Resolve(null, "amb"));
        Assert.True(Guid.TryParse(ReviewCorrelation.Resolve(null, null), out _));
    }
}

public sealed class ReviewProblemDetailsTests
{
    private const string Path = "/api/v1/reviews/x/draft";

    private static ReviewProblemDetails Map(Exception e) => ReviewProblemMapper.Map(e, Path, "corr-1");

    private static void Assert_(ReviewProblemDetails p, int status, string type)
    {
        Assert.Equal(status, p.Status);
        Assert.Equal("https://api.example.com/problems/" + type, p.Type);
        Assert.Equal(Path, p.Instance);
        Assert.Equal("corr-1", p.CorrelationId);
    }

    [Fact] public void Status_400() { var p = Map(new ReviewRequestValidationException(new[] { new ValidationErrorDto("page", "bad", "OutOfRange") })); Assert_(p, 400, "validation-error"); Assert.Single(p.Errors!); }
    [Fact] public void Status_400_For_Malformed_Json() => Assert_(Map(new JsonException("x")), 400, "validation-error");
    [Fact] public void Status_401() => Assert_(Map(new ReviewUnauthorizedException()), 401, "unauthorized");
    [Fact] public void Status_403() => Assert_(Map(new ReviewForbiddenException()), 403, "forbidden");
    [Fact] public void Status_403_For_Domain_Forbidden() => Assert_(Map(new ReviewDomainException(ReviewFailureKind.Forbidden, "no")), 403, "forbidden");
    [Fact] public void Status_404() => Assert_(Map(new ReviewNotFoundException(Guid.NewGuid())), 404, "not-found");
    [Fact] public void Status_409_Invalid_Transition() => Assert_(Map(new ReviewDomainException(ReviewFailureKind.InvalidTransition, "bad")), 409, "state-conflict");
    [Fact] public void Status_409_RowVersion_Mismatch() => Assert_(Map(new ReviewConcurrencyException()), 409, "state-conflict");
    [Fact] public void Status_422() { var p = Map(new ReviewUnprocessableException("x", new[] { new ValidationErrorDto("f", "m", "MissingRequiredField") })); Assert_(p, 422, "unprocessable-entity"); Assert.Equal("MissingRequiredField", p.Errors![0].Code); }
    [Fact] public void Status_422_For_Domain_Validation() => Assert_(Map(new ReviewDomainException(ReviewFailureKind.Validation, "x")), 422, "unprocessable-entity");

    [Fact]
    public void Status_423_Carries_LockedBy_And_ExpiresAt_At_Top_Level()
    {
        var owner = Guid.NewGuid();
        var until = new DateTime(2026, 10, 22, 11, 15, 0, DateTimeKind.Utc);
        var p = Map(new ReviewDomainException(ReviewFailureKind.LockNotHeld, "locked", owner, until));
        Assert_(p, 423, "review-locked");
        var json = JsonSerializer.Serialize(p);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(owner.ToString(), doc.RootElement.GetProperty("lockedBy").GetString());
        Assert.Equal("2026-10-22T11:15:00Z", doc.RootElement.GetProperty("expiresAt").GetDateTime().ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"));
    }

    [Fact]
    public void Status_500_Leaks_No_Internal_Detail()
    {
        var p = Map(new InvalidOperationException("connection string secret"));
        Assert_(p, 500, "internal-error");
        Assert.DoesNotContain("secret", p.Detail);
        Assert.Null(p.Errors);
    }
}

public sealed class ReviewValidatorTests
{
    private static string Rv => ReviewRowVersion.Encode(new byte[] { 1, 2 });
    private static ModifiedFieldDto Field(string? value = "v", LocationMetadata? loc = null) => new(Guid.NewGuid(), value, loc);
    private static void Invalid(FluentValidation.Results.ValidationResult r, string code) => Assert.Contains(r.Errors, e => e.ErrorCode == code);

    [Fact]
    public void Draft_Valid_Passes_And_Partial_Is_Allowed() =>
        Assert.True(new SaveReviewDraftRequestValidator().Validate(new SaveReviewDraftRequest(new[] { Field() }, "n", Rv)).IsValid);

    [Fact]
    public void Draft_RowVersion_Required_And_Base64()
    {
        Assert.False(new SaveReviewDraftRequestValidator().Validate(new SaveReviewDraftRequest(null, null, null)).IsValid);
        Invalid(new SaveReviewDraftRequestValidator().Validate(new SaveReviewDraftRequest(null, null, "***")), "InvalidRowVersion");
    }

    [Fact]
    public void Notes_Boundary_2000()
    {
        Assert.True(new SaveReviewDraftRequestValidator().Validate(new SaveReviewDraftRequest(null, new string('a', 2000), Rv)).IsValid);
        Invalid(new SaveReviewDraftRequestValidator().Validate(new SaveReviewDraftRequest(null, new string('a', 2001), Rv)), "TooLong");
    }

    [Fact]
    public void ModifiedFields_Boundary_500_And_Unique()
    {
        Assert.True(new ApproveReviewRequestValidator().Validate(new ApproveReviewRequest(Enumerable.Range(0, 500).Select(_ => Field()).ToList(), null, Rv)).IsValid);
        Invalid(new ApproveReviewRequestValidator().Validate(new ApproveReviewRequest(Enumerable.Range(0, 501).Select(_ => Field()).ToList(), null, Rv)), "TooMany");
        var dup = Field();
        Invalid(new ApproveReviewRequestValidator().Validate(new ApproveReviewRequest(new[] { dup, dup }, null, Rv)), "DuplicateFieldId");
    }

    [Fact]
    public void FieldValue_Boundary_4000()
    {
        Assert.True(new SaveReviewDraftRequestValidator().Validate(new SaveReviewDraftRequest(new[] { Field(new string('a', 4000)) }, null, Rv)).IsValid);
        Invalid(new SaveReviewDraftRequestValidator().Validate(new SaveReviewDraftRequest(new[] { Field(new string('a', 4001)) }, null, Rv)), "TooLong");
    }

    [Theory]
    [InlineData(1, 0, 0, 1, 1, true)]
    [InlineData(0, 0, 0, 1, 1, false)]
    [InlineData(1, -1, 0, 1, 1, false)]
    [InlineData(1, 0, -1, 1, 1, false)]
    [InlineData(1, 0, 0, 0, 1, false)]
    [InlineData(1, 0, 0, 1, 0, false)]
    public void LocationMetadata_Ranges(int page, int x, int y, int w, int h, bool valid)
    {
        var loc = new LocationMetadata { PageNumber = page, X = x, Y = y, Width = w, Height = h };
        Assert.Equal(valid, new ModifiedFieldValidator().Validate(Field("v", loc)).IsValid);
    }

    [Fact]
    public void Reject_Reason_Required_Notes_Optional_With_Limits()
    {
        var v = new RejectReviewRequestValidator();
        Assert.True(v.Validate(new RejectReviewRequest(new string('r', 100), new string('n', 2000), Rv)).IsValid);
        Assert.False(v.Validate(new RejectReviewRequest(null, "n", Rv)).IsValid);
        Assert.True(v.Validate(new RejectReviewRequest("r", "", Rv)).IsValid); // comments are optional
        Assert.True(v.Validate(new RejectReviewRequest("r", null, Rv)).IsValid);
        Assert.False(v.Validate(new RejectReviewRequest(new string('r', 101), "n", Rv)).IsValid);
        Assert.False(v.Validate(new RejectReviewRequest("r", new string('n', 2001), Rv)).IsValid);
    }

    [Fact]
    public void Assign_And_Reassign_Require_Target_And_RowVersion()
    {
        Assert.True(new AssignReviewRequestValidator().Validate(new AssignReviewRequest(Guid.NewGuid(), null, Rv)).IsValid);
        Assert.False(new AssignReviewRequestValidator().Validate(new AssignReviewRequest(Guid.Empty, null, Rv)).IsValid);
        Assert.True(new ReassignReviewRequestValidator().Validate(new ReassignReviewRequest(Guid.NewGuid(), "Unavailable", null, Rv)).IsValid);
        Assert.False(new ReassignReviewRequestValidator().Validate(new ReassignReviewRequest(Guid.NewGuid(), "", null, Rv)).IsValid);
        Assert.False(new ReassignReviewRequestValidator().Validate(new ReassignReviewRequest(Guid.NewGuid(), "r", null, null)).IsValid);
    }

    [Theory]
    [InlineData(1, 1, null, true)]
    [InlineData(0, 10, null, false)]
    [InlineData(1, 0, null, false)]
    [InlineData(1, 100, null, true)]
    [InlineData(1, 101, null, false)]
    public void Paging_Boundaries(int page, int size, string? search, bool valid) =>
        Assert.Equal(valid, new ReviewPagingParametersValidator().Validate(new ReviewPagingParameters(page, size, search)).IsValid);

    [Fact]
    public void Search_Boundary_200()
    {
        Assert.True(new ReviewPagingParametersValidator().Validate(new ReviewPagingParameters(1, 10, new string('s', 200))).IsValid);
        Assert.False(new ReviewPagingParametersValidator().Validate(new ReviewPagingParameters(1, 10, new string('s', 201))).IsValid);
    }

    [Fact]
    public void Violations_Become_A_400_With_Errors()
    {
        var result = new RejectReviewRequestValidator().Validate(new RejectReviewRequest(null, null, null));
        var ex = Assert.Throws<ReviewRequestValidationException>(() => ReviewValidation.ThrowIfInvalid(result));
        Assert.True(ex.Errors.Count >= 3);
        Assert.Equal(400, ReviewProblemMapper.Map(ex, "/x", null).Status);
    }
}
