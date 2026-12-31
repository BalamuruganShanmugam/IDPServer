using System.Net;
using System.Security.Claims;
using BoldIdp.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace BoldIdp.HostingTests;

/// <summary>The app that uses the library keeps its own pages, sign-in and services (SV-HOSTING AC-3).</summary>
public sealed class AppUnchangedTests
{
    [Fact]
    public async Task Pages_sign_in_and_services_of_the_app_are_the_same_with_and_without_the_library()
    {
        var without = await AnswersAsync(withLibrary: false);
        var with = await AnswersAsync(withLibrary: true);

        Assert.Equal(without, with);
        // The answers are the ones the app meant, not twice the same error.
        Assert.Contains(without, a => a.StartsWith("GET /hello signed out: 200", StringComparison.Ordinal));
        Assert.Contains(without, a => a.StartsWith("GET /me signed out: 302", StringComparison.Ordinal));
        Assert.Contains(without, a => a.StartsWith("GET /me signed in: 200", StringComparison.Ordinal) && a.Contains("Mia", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_the_client_and_its_runtime_are_added_to_the_services_of_the_app()
    {
        var builder = WebApplication.CreateBuilder();
        var before = builder.Services.ToHashSet();

        builder.Services.AddBoldIdp(_ => { });

        Assert.All(before, s => Assert.Contains(s, builder.Services));
        Assert.Equal(
            [nameof(BoldIdpRuntime), nameof(IBoldIdpClient), nameof(IHostedService)],
            builder.Services.Where(s => !before.Contains(s)).Select(s => s.ServiceType.Name).Order(StringComparer.Ordinal));
    }

    private static async Task<string[]> AnswersAsync(bool withLibrary)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"boldidp-hosting-tests-{Guid.NewGuid():N}");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o => o.LoginPath = "/my-login");
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(new Greeting("Hello from the app"));
        if (withLibrary)
        {
            builder.Services.AddBoldIdp(o =>
            {
                o.SignIn = BoldIdpSignIn.App;
                o.DatabaseProvider = "InMemory";
                o.StorageProvider = "Local";
                o.StorageRootPath = Path.Combine(folder, "files");
                o.SecretEncryptionKey = Convert.ToBase64String(new byte[32]);
                o.Settings["ApiIntake:DataProtectionKeysPath"] = Path.Combine(folder, "keys");
            });
        }

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/hello", (Greeting greeting) => greeting.Text);
        app.MapGet("/time", () => Results.Json(new { At = new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc), Amount = 1.50m }));
        app.MapGet("/me", (ClaimsPrincipal user) => user.Identity!.Name).RequireAuthorization();
        app.MapGet("/sign-in", (HttpContext http) => http.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "Mia")], "app"))));
        await app.StartAsync();
        try
        {
            if (withLibrary) Assert.NotEmpty(await app.Services.GetRequiredService<IBoldIdpClient>().Destinations.ListTypesAsync(TestApp.Caller(BoldIdpRole.TenantAdmin())));

            using var http = app.GetTestClient();
            var answers = new List<string>();
            // The last two are Bold IDP server addresses: the library must not add them to the app.
            string[] pages = ["/hello", "/time", "/me", "/missing", "/api/v1/documents", "/health/ready"];
            foreach (var page in pages) answers.Add(await AnswerAsync(http, page, "signed out"));
            using (var signIn = await http.GetAsync("/sign-in"))
            {
                Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
                http.DefaultRequestHeaders.Add("Cookie", signIn.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
            }

            foreach (var page in pages) answers.Add(await AnswerAsync(http, page, "signed in"));
            return [.. answers];
        }
        finally
        {
            await app.StopAsync();
            TestApp.DeleteFolder(folder);
        }
    }

    private static async Task<string> AnswerAsync(HttpClient http, string page, string who)
    {
        using var answer = await http.GetAsync(page);
        var headers = answer.Headers.Concat(answer.Content.Headers).Select(h => $"{h.Key}={string.Join(',', h.Value)}").Order(StringComparer.Ordinal);
        return $"GET {page} {who}: {(int)answer.StatusCode} {string.Join(';', headers)} {await answer.Content.ReadAsStringAsync()}";
    }

    private sealed record Greeting(string Text);
}
