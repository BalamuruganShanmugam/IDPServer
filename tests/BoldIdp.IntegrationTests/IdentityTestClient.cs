using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BoldIdp.Infrastructure.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>Shared helpers for identity integration tests. Development bootstrap admin: john@bold-idp.local / demo1234.</summary>
internal static class IdentityTestClient
{
    public const string AdminEmail = "john@bold-idp.local";
    public const string AdminPassword = "demo1234";
    public const string NewUserPassword = "Passw0rd1";

    public static string UniqueEmail(string prefix) => $"{prefix}-{Guid.NewGuid():N}@contoso.example";

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    public static async Task<JsonElement> LoginAsync(HttpClient client, string email = AdminEmail, string password = AdminPassword)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    public static async Task<string> LoginTokenAsync(HttpClient client, string email = AdminEmail, string password = AdminPassword) =>
        (await LoginAsync(client, email, password)).GetProperty("accessToken").GetString()!;

    public static HttpRequestMessage Authed(HttpMethod method, string url, string token, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    /// <summary>Development placeholder identity (X-User-* headers), as the other integration tests use.</summary>
    public static HttpRequestMessage Placeholder(HttpMethod method, string url, object? body = null, string? permissions = null, string? userId = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-User-Id", userId ?? Guid.NewGuid().ToString());
        request.Headers.Add("X-User-Name", "Test Admin");
        if (permissions is not null) request.Headers.Add("X-User-Permissions", permissions);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    public static string TokenFromAcceptUrl(string acceptUrl) =>
        QueryHelpers.ParseQuery(new Uri(acceptUrl).Query)["token"].ToString();

    /// <summary>The raw invitation token most recently sent to that email.</summary>
    public static string LatestInvitationToken(WebApplicationFactory<Program> factory, string email) =>
        TokenFromAcceptUrl(factory.Services.GetRequiredService<InMemoryInvitationOutbox>().LatestFor(email)!.AcceptUrl);

    /// <summary>Admin invites a user with one role (allSchemas = true). Returns the new user id.</summary>
    public static async Task<Guid> InviteAsync(HttpClient client, string adminToken, string name, string email, string role)
    {
        var created = await client.SendAsync(Authed(HttpMethod.Post, "/api/v1/admin/users", adminToken,
            new { name, email, roles = new[] { new { role, allSchemas = true, schemaIds = Array.Empty<string>() } } }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await JsonAsync(created)).GetProperty("id").GetGuid();
    }

    /// <summary>Admin invites a user with one role (allSchemas = true), the user accepts. Returns the new user id.</summary>
    public static async Task<Guid> InviteAndAcceptAsync(WebApplicationFactory<Program> factory, HttpClient client, string adminToken, string name, string email, string role)
    {
        var id = await InviteAsync(client, adminToken, name, email, role);
        var token = LatestInvitationToken(factory, email);
        var accepted = await client.PostAsJsonAsync("/api/v1/auth/invitations/accept",
            new { token, password = NewUserPassword, confirmPassword = NewUserPassword });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        return id;
    }
}
