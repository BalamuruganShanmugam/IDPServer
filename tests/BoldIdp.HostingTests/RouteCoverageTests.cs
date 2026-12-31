using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;
using BoldIdp.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BoldIdp.HostingTests;

/// <summary>Nothing the server offers is missing in the library (SV-HOSTING AC-15).</summary>
public sealed class RouteCoverageTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    private const string Api = "/api/v{version:apiVersion}";
    private const string Documents = Api + "/documents";
    private const string Package = Api + "/schema-packages/{packageId}";

    /// <summary>Routes without a method of their own, and the method that does the same with the same permission.</summary>
    private static readonly Dictionary<string, string> Replaced = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GET " + Documents + "/{id:guid}/download"] = "Documents.OpenFileAsync",
        // The older review of one document; the /reviews methods are its newer form.
        ["GET " + Documents + "/{documentId:guid}/review"] = "Reviews.GetAsync",
        ["POST " + Documents + "/{documentId:guid}/review/fields"] = "Reviews.SaveDraftAsync",
        ["POST " + Documents + "/{documentId:guid}/review/save"] = "Reviews.SaveDraftAsync",
        ["POST " + Documents + "/{documentId:guid}/review/approve"] = "Reviews.ApproveAsync",
        ["POST " + Documents + "/{documentId:guid}/review/reject"] = "Reviews.RejectAsync",
        ["GET " + Api + "/source-activity"] = "EmailSources.ListActivityAsync",
        ["GET " + Package + "/export"] = "Schemas.ExportAsync",
        // Short answers without details, for tools that watch the server.
        ["GET /health/live"] = "Health.CheckAsync",
        ["GET /health/ready"] = "Health.CheckAsync"
    };

    /// <summary>The parts of a package: Schemas.GetAsync returns all of them.</summary>
    private static readonly string[] PackageParts =
    [
        "/schema", "/schema/rules", "/classifier", "/mapping", "/validation", "/validation/configuration", "/designer", "/test-assets",
        "/test-assets/files", "/test-assets/files/{fileName}", "/documentation", "/documentation/sections/{section}"
    ];

    /// <summary>The changes of a package: Schemas.SaveAsync takes each of them.</summary>
    private static readonly string[] PackageChanges =
    [
        "PUT /schema", "PUT /schema/rules", "POST /schema/fields", "PATCH /schema/fields/{fieldId}", "DELETE /schema/fields/{fieldId}",
        "POST /classifier/keywords", "PATCH /classifier/keywords/{keywordId}", "DELETE /classifier/keywords/{keywordId}",
        "POST /classifier/patterns", "DELETE /classifier/patterns/{patternId}",
        "POST /classifier/rules", "PATCH /classifier/rules/{ruleId}", "DELETE /classifier/rules/{ruleId}", "PATCH /classifier/llm",
        "PUT /mapping", "POST /mapping/entries", "PATCH /mapping/entries/{entryId}", "DELETE /mapping/entries/{entryId}", "POST /mapping/destinations",
        "PUT /validation", "PUT /validation/client", "POST /validation/rules", "PATCH /validation/rules/{ruleId}", "DELETE /validation/rules/{ruleId}", "PUT /designer",
        "PUT /test-assets", "POST /test-assets/cases", "PATCH /test-assets/cases/{caseId}", "DELETE /test-assets/cases/{caseId}", "POST /test-assets/files",
        "PUT /readme", "PUT /documentation", "PATCH /documentation/sections/{section}"
    ];

    /// <summary>Routes the library leaves out on purpose.</summary>
    private static readonly Dictionary<string, string> LeftOut = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GET /"] = "opens the API pages of the server",
        ["POST " + Api + "/email-sources/{id:guid}/simulated-messages"] = "a hidden test tool that puts an email into a pretended mailbox, in development only"
    };

    [Fact]
    public void Every_server_route_has_a_library_method()
    {
        var routes = Routes();
        var replaced = AllReplaced();
        var covered = Operations.All.Values.Select(o => $"{o.HttpMethod} {o.Route}").Concat(replaced.Keys).Concat(LeftOut.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.True(routes.Count > 270, $"Only {routes.Count} routes were found.");
        Assert.Equal(string.Empty, string.Join(Environment.NewLine, routes.Keys.Where(r => !covered.Contains(r)).Order()));
        Assert.Empty(replaced.Keys.Concat(LeftOut.Keys).Except(routes.Keys, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_role_that_may_call_a_replacement_may_also_call_the_route()
    {
        var routes = Routes();

        foreach (var (route, method) in AllReplaced())
        {
            var needed = routes[route].Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).OfType<string>().ToArray();
            foreach (var role in UserRoles.DisplayOrder)
            {
                var permissions = RolePermissionMap.PermissionsFor([role]);
                Assert.True(!Operations.All[method].Permissions.All(permissions.Contains) || needed.All(permissions.Contains), $"{role} may call {method}, but not {route}.");
            }
        }
    }

    private static Dictionary<string, string> AllReplaced()
    {
        var all = new Dictionary<string, string>(Replaced, StringComparer.OrdinalIgnoreCase);
        foreach (var part in PackageParts) all.Add("GET " + Package + part, "Schemas.GetAsync");
        foreach (var change in PackageChanges) all.Add(change.Replace(" ", " " + Package, StringComparison.Ordinal), "Schemas.SaveAsync");
        return all;
    }

    /// <summary>Every route of the running server. A route without a method of its own counts as GET.</summary>
    private Dictionary<string, RouteEndpoint> Routes() => server.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
        .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"]).Select(m => (Route: m + " /" + e.RoutePattern.RawText!.TrimStart('/'), Endpoint: e)))
        .DistinctBy(r => r.Route, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(r => r.Route, r => r.Endpoint, StringComparer.OrdinalIgnoreCase);
}
