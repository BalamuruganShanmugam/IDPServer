using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace BoldIdp.ArchitectureTests;

/// <summary>
/// Security rules that keep the fixes of the 2026-12-16 review from coming back: every endpoint states who may call it, only the
/// approved endpoints are open to anyone, integration changes need the manage permission, and stored secrets are never encrypted
/// with the public development key outside development.
/// </summary>
public sealed class SecurityRulesTests
{
    /// <summary>Endpoints that must work without signing in. Adding one here is a security decision: get it reviewed.</summary>
    private static readonly HashSet<string> ApprovedAnonymous = new(StringComparer.Ordinal)
    {
        "AuthController.Login",
        "AuthController.Inspect",
        "AuthController.Accept",
        "AuthController.ForgotPassword",
        "AuthController.InspectPasswordReset",
        "AuthController.ResetPassword",
        "EmailSourcesController.SignInCallback", // the mail provider's OAuth redirect; it checks the signed state value
        "InboundController.Upload",              // API sources authenticate with their own key (ApiIntakeSecurity)
        "InboundController.Status",
    };

    private static IEnumerable<(Type Controller, MethodInfo Action)> Actions() =>
        typeof(BoldIdp.Server.ServerApp).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any())
                .Select(m => (t, m)));

    /// <summary>A request that names one document and has no schema check would open the documents of all schemas to a limited user (SG-06).</summary>
    [Fact]
    public void Every_Request_About_One_Document_Checks_The_Schemas_Of_The_Caller()
    {
        var open = typeof(BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(MediatR.IBaseRequest).IsAssignableFrom(t) && t.GetProperty("DocumentId") is not null)
            .Where(t => !typeof(BoldIdp.Application.Reviews.Authorization.IDocumentScopedRequest).IsAssignableFrom(t))
            .Select(t => t.Name);
        Assert.Empty(open);
    }

    /// <summary>The same for a request that names one review (SG-29).</summary>
    [Fact]
    public void Every_Request_About_One_Review_Checks_The_Schemas_Of_The_Caller()
    {
        var open = typeof(BoldIdp.Application.Reviews.Authorization.IReviewScopedRequest).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(MediatR.IBaseRequest).IsAssignableFrom(t) && t.GetProperty("ReviewId") is not null)
            .Where(t => !typeof(BoldIdp.Application.Reviews.Authorization.IReviewScopedRequest).IsAssignableFrom(t))
            .Select(t => t.Name);
        Assert.Empty(open);
    }

    private static bool Has<T>(Type controller, MethodInfo action) where T : Attribute =>
        action.GetCustomAttributes<T>(inherit: true).Any() || controller.GetCustomAttributes<T>(inherit: true).Any();

    [Fact]
    public void Every_endpoint_states_who_may_call_it()
    {
        var missing = Actions()
            .Where(a => !Has<AuthorizeAttribute>(a.Controller, a.Action) && !Has<AllowAnonymousAttribute>(a.Controller, a.Action))
            .Select(a => $"{a.Controller.Name}.{a.Action.Name}")
            .ToList();
        Assert.True(missing.Count == 0, "Add [Authorize(Policy = ...)] (or a reviewed [AllowAnonymous]) to: " + string.Join(", ", missing));
    }

    [Fact]
    public void Only_approved_endpoints_are_open_to_anyone()
    {
        var open = Actions()
            .Where(a => Has<AllowAnonymousAttribute>(a.Controller, a.Action))
            .Select(a => $"{a.Controller.Name}.{a.Action.Name}")
            .Where(name => !ApprovedAnonymous.Contains(name))
            .Distinct()
            .ToList();
        Assert.True(open.Count == 0, "These endpoints allow anonymous callers but are not approved in SecurityRulesTests: " + string.Join(", ", open));
    }

    [Theory]
    [InlineData("EnvironmentVariablesController")]
    [InlineData("IntegrationDestinationsController")]
    [InlineData("IntegrationSourcesController")]
    [InlineData("EmailIntakeController")]
    [InlineData("OneDriveController")]
    public void Integration_changes_need_the_manage_permission(string controllerName)
    {
        var changes = Actions()
            .Where(a => a.Controller.Name == controllerName)
            .Where(a => a.Action.GetCustomAttributes<HttpMethodAttribute>(true).Any(h => h.HttpMethods.Any(m => m is "POST" or "PUT" or "DELETE" or "PATCH")))
            .ToList();
        Assert.NotEmpty(changes);
        foreach (var (controller, action) in changes)
        {
            var policies = action.GetCustomAttributes<AuthorizeAttribute>(true).Concat(controller.GetCustomAttributes<AuthorizeAttribute>(true)).Select(p => p.Policy);
            Assert.True(policies.Contains(BoldIdp.Application.EmailIntake.EmailIntakePermissions.Manage),
                $"{controller.Name}.{action.Name} changes integration settings and must require EmailIntakePermissions.Manage.");
        }
    }

    [Fact]
    public void Secrets_are_not_encrypted_with_the_development_key_outside_development()
    {
        var empty = new ConfigurationBuilder().Build();
        Assert.Throws<InvalidOperationException>(() => BoldIdp.Infrastructure.Integrations.AesGcmSecretProtector.Create(empty, allowDevelopmentKey: false));

        var configured = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Integrations:SecretEncryptionKey"] = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()),
        }).Build();
        var protector = BoldIdp.Infrastructure.Integrations.AesGcmSecretProtector.Create(configured, allowDevelopmentKey: false);
        Assert.Equal("s3cret", protector.Unprotect(protector.Protect("s3cret")));
    }
}
