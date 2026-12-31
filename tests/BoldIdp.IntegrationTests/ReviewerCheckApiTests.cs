using System.Net;
using System.Text.Json;
using BoldIdp.Application;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Identity;
using BoldIdp.Domain;
using BoldIdp.Domain.Identity;
using BoldIdp.Domain.Reviews;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static BoldIdp.IntegrationTests.IdentityTestClient;

namespace BoldIdp.IntegrationTests;

/// <summary>A review can be given only to an active user with a review role, checked against the real users.</summary>
public sealed class ReviewerCheckApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public ReviewerCheckApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private T Service<T>() where T : notnull => _factory.Services.GetRequiredService<T>();

    private async Task<Guid> UserAsync(UserRole role, bool deactivated = false)
    {
        var user = TenantUser.CreateActive(DefaultTenant.Id, "User", UniqueEmail("reviewer"), new[] { new RoleAssignment(role, true, Array.Empty<string>()) },
            Service<IUserPasswordHasher>().Hash(NewUserPassword), DateTimeOffset.UtcNow);
        if (deactivated) user.Disable(DateTimeOffset.UtcNow);
        await Service<ITenantUserRepository>().SaveAsync(user);
        return user.Id;
    }

    private async Task<HttpStatusCode> AssignAsync(string admin, Guid reviewerId)
    {
        var field = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "A", FieldValue = "v", Confidence = 0.4m, ValidationStatus = "NeedsReview" };
        var review = Review.Create(DefaultTenant.Id, Guid.NewGuid(), Guid.NewGuid(), "d.pdf", "Invoice", new[] { ReviewReason.LowConfidence }, new[] { field }, DateTime.UtcNow);
        await Service<IReviewRepository>().SaveAsync(review);
        var client = _factory.CreateClient();
        var workspace = await client.SendAsync(Authed(HttpMethod.Get, $"/api/v1/reviews/{review.Id}/workspace", admin));
        var rowVersion = workspace.Headers.ETag!.Tag.Trim('"');
        return (await client.SendAsync(Authed(HttpMethod.Post, $"/api/v1/reviews/{review.Id}/assign", admin, new { reviewerId, rowVersion }))).StatusCode;
    }

    [Fact]
    public async Task Only_active_users_with_a_review_role_can_be_assigned()
    {
        var admin = await LoginTokenAsync(_factory.CreateClient());

        foreach (var role in new[] { UserRole.TenantAdmin, UserRole.ManualReviewOperator, UserRole.ProcessingSupervisor })
        {
            Assert.Equal(HttpStatusCode.OK, await AssignAsync(admin, await UserAsync(role)));
        }

        Assert.Equal(HttpStatusCode.BadRequest, await AssignAsync(admin, await UserAsync(UserRole.DocumentProcessor)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await AssignAsync(admin, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await AssignAsync(admin, await UserAsync(UserRole.ManualReviewOperator, deactivated: true)));
    }
}
