using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BoldIdp.Application.ApiIntake;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Syncfusion.Pdf;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>S-009E admin API and inbound API (spec section 7.1.6).</summary>
public sealed class ApiIntakeApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");
    private readonly WebApplicationFactory<Program> _factory;

    public ApiIntakeApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    // ---------- helpers (SRV-09) ----------

    private HttpClient Client(Dictionary<string, string?>? settings = null) =>
        (settings is null ? _factory : _factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(settings)))).CreateClient();

    private static HttpRequestMessage Admin(HttpMethod method, string url, object? body = null, string? permissions = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-User-Id", Guid.NewGuid().ToString());
        request.Headers.Add("X-User-Name", "Test Admin");
        if (permissions is not null)
        {
            request.Headers.Add("X-User-Permissions", permissions);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response)
    {
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) ? data : root;
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await JsonOf(response)).TryGetProperty("code", out var code) ? code.GetString() : null;

    private sealed record Created(string Id, string Path, string ApiKey, string? Secret);

    private static async Task<Created> CreateSourceAsync(HttpClient client, bool signing = false, int maxFileSizeMb = 50, string[]? ips = null)
    {
        var response = await client.SendAsync(Admin(HttpMethod.Post, "/api/v1/api-sources", new
        {
            name = "Test " + Guid.NewGuid().ToString("N")[..8],
            description = "",
            maxFileSizeMb,
            allowedIpRanges = ips ?? Array.Empty<string>(),
            signingEnabled = signing
        }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await JsonOf(response);
        var source = json.GetProperty("source");
        var secret = json.TryGetProperty("hmacSecret", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        return new Created(source.GetProperty("id").GetString()!, source.GetProperty("endpointPath").GetString()!, json.GetProperty("apiKey").GetString()!, secret);
    }

    [Fact]
    public async Task The_shown_address_is_the_public_url()
    {
        var client = Client(new() { ["App:PublicUrl"] = "https://idp.company.com/" });

        var settings = await JsonOf(await client.SendAsync(Admin(HttpMethod.Get, "/api/v1/api-sources/settings")));

        Assert.Equal("https://idp.company.com", settings.GetProperty("publicBaseUrl").GetString());
    }

    private static async Task<HttpRequestMessage> Upload(
        string path, string? apiKey, byte[] file, string fileName = "invoice.png", string? secret = null, long? timestamp = null,
        string? idempotencyKey = null, string? externalReference = null)
    {
        var form = new MultipartFormDataContent("boldidp-test-boundary");
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(part, "file", fileName);
        if (externalReference is not null)
        {
            form.Add(new StringContent(externalReference), "externalReference");
        }

        var body = await form.ReadAsByteArrayAsync();
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = form.Headers.ContentType;
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        if (apiKey is not null)
        {
            request.Headers.Add("X-Api-Key", apiKey);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        if (secret is not null)
        {
            var ts = (timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString(CultureInfo.InvariantCulture);
            request.Headers.Add("X-Timestamp", ts);
            request.Headers.Add("X-Signature", HmacSignatureVerifier.Compute(secret, ts, body));
        }

        return request;
    }

    private static byte[] Pdf(int pages)
    {
        using var document = new PdfDocument();
        for (var i = 0; i < pages; i++)
        {
            document.Pages.Add();
        }

        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    // ---------- admin API (SRV-09) ----------

    [Fact]
    public async Task Create_returns_key_once_and_list_never_shows_it()
    {
        var client = Client();
        var created = await CreateSourceAsync(client);
        Assert.StartsWith("bdi_", created.ApiKey);
        Assert.StartsWith("/api/v1/inbound/src_", created.Path);
        var list = await client.SendAsync(Admin(HttpMethod.Get, "/api/v1/api-sources"));
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.DoesNotContain(created.ApiKey, await list.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Create_needs_manage_permission()
    {
        var response = await Client().SendAsync(Admin(HttpMethod.Post, "/api/v1/api-sources", new { name = "Read only", maxFileSizeMb = 50 }, permissions: "Integrations.Read"));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Create_validates_fields()
    {
        var response = await Client().SendAsync(Admin(HttpMethod.Post, "/api/v1/api-sources", new { name = "ab", maxFileSizeMb = 0, allowedIpRanges = new[] { "10.0.0.1/8" } }));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"name\"", text);
        Assert.Contains("\"maxFileSizeMb\"", text);
        Assert.Contains("\"allowedIpRanges\"", text);
    }

    // ---------- inbound upload (SRV-10) ----------

    [Fact]
    public async Task Valid_png_is_accepted_and_listed_in_activity()
    {
        var client = Client();
        var source = await CreateSourceAsync(client);
        var response = await client.SendAsync(await Upload(source.Path, source.ApiKey, Png, externalReference: "INV-1001"));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
        var json = await JsonOf(response);
        Assert.Equal("Queued", json.GetProperty("status").GetString());
        Assert.Equal("INV-1001", json.GetProperty("externalReference").GetString());
        var activity = await client.SendAsync(Admin(HttpMethod.Get, $"/api/v1/api-sources/{source.Id}/requests"));
        Assert.Contains("Accepted", await activity.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Missing_wrong_and_unknown_credentials_are_401()
    {
        var client = Client();
        var source = await CreateSourceAsync(client);
        var missing = await client.SendAsync(await Upload(source.Path, null, Png));
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal("ApiKeyMissing", await CodeOf(missing));
        var wrong = await client.SendAsync(await Upload(source.Path, "bdi_wrong", Png));
        Assert.Equal("ApiKeyInvalid", await CodeOf(wrong));
        var unknown = await client.SendAsync(await Upload("/api/v1/inbound/src_AAAAAAAAAAAAAAAAAAAAAAAA", source.ApiKey, Png));
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal("ApiKeyInvalid", await CodeOf(unknown));
    }

    [Fact]
    public async Task Renamed_zip_is_415_and_too_large_is_413()
    {
        var client = Client();
        var source = await CreateSourceAsync(client, maxFileSizeMb: 1);
        var zip = await client.SendAsync(await Upload(source.Path, source.ApiKey, new byte[] { 0x50, 0x4B, 0x03, 0x04, 1, 2, 3 }, "invoice.pdf"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, zip.StatusCode);
        Assert.Equal("UnsupportedFileType", await CodeOf(zip));
        var big = Png.Concat(new byte[1_600_000]).ToArray();
        var tooLarge = await client.SendAsync(await Upload(source.Path, source.ApiKey, big));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Equal("FileTooLarge", await CodeOf(tooLarge));
    }

    [Fact]
    public async Task Signature_rules_apply_when_signing_is_on()
    {
        var client = Client();
        var source = await CreateSourceAsync(client, signing: true);
        Assert.NotNull(source.Secret);
        Assert.Equal(HttpStatusCode.Accepted, (await client.SendAsync(await Upload(source.Path, source.ApiKey, Png, secret: source.Secret))).StatusCode);
        Assert.Equal("SignatureMissing", await CodeOf(await client.SendAsync(await Upload(source.Path, source.ApiKey, Png))));
        Assert.Equal("SignatureInvalid", await CodeOf(await client.SendAsync(await Upload(source.Path, source.ApiKey, Png, secret: "bdi_hs_wrong"))));
        var old = DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds();
        Assert.Equal("SignatureExpired", await CodeOf(await client.SendAsync(await Upload(source.Path, source.ApiKey, Png, secret: source.Secret, timestamp: old))));
    }

    [Fact]
    public async Task Idempotency_replays_same_file_and_rejects_other_file()
    {
        var client = Client();
        var source = await CreateSourceAsync(client);
        var first = await client.SendAsync(await Upload(source.Path, source.ApiKey, Png, idempotencyKey: "INV-7"));
        var second = await client.SendAsync(await Upload(source.Path, source.ApiKey, Png, idempotencyKey: "INV-7"));
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.True(second.Headers.Contains("Idempotent-Replay"));
        Assert.Equal((await JsonOf(first)).GetProperty("documentId").GetString(), (await JsonOf(second)).GetProperty("documentId").GetString());
        var other = await client.SendAsync(await Upload(source.Path, source.ApiKey, Pdf(1), "other.pdf", idempotencyKey: "INV-7"));
        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        Assert.Equal("IdempotencyConflict", await CodeOf(other));
    }

    [Fact]
    public async Task Disabled_source_is_403_and_enabled_again_works()
    {
        var client = Client();
        var source = await CreateSourceAsync(client);
        await client.SendAsync(Admin(HttpMethod.Post, $"/api/v1/api-sources/{source.Id}/disable"));
        Assert.Equal("SourceDisabled", await CodeOf(await client.SendAsync(await Upload(source.Path, source.ApiKey, Png))));
        await client.SendAsync(Admin(HttpMethod.Post, $"/api/v1/api-sources/{source.Id}/enable"));
        Assert.Equal(HttpStatusCode.Accepted, (await client.SendAsync(await Upload(source.Path, source.ApiKey, Png))).StatusCode);
    }

    [Fact]
    public async Task Ip_allowlist_blocks_other_callers()
    {
        // The test server's caller address is loopback or empty, so this allowlist refuses it.
        var client = Client();
        var source = await CreateSourceAsync(client, ips: new[] { "203.0.113.0/24" });
        var response = await client.SendAsync(await Upload(source.Path, source.ApiKey, Png));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("IpNotAllowed", await CodeOf(response));
    }

    [Fact]
    public async Task Regenerated_key_with_grace_keeps_old_key_until_revoked()
    {
        var client = Client();
        var source = await CreateSourceAsync(client);
        var regen = await client.SendAsync(Admin(HttpMethod.Post, $"/api/v1/api-sources/{source.Id}/api-key/regenerate", new { gracePeriod = "OneDay" }));
        Assert.Equal(HttpStatusCode.OK, regen.StatusCode);
        var newKey = (await JsonOf(regen)).GetProperty("value").GetString()!;
        Assert.Equal(HttpStatusCode.Accepted, (await client.SendAsync(await Upload(source.Path, source.ApiKey, Png))).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await client.SendAsync(await Upload(source.Path, newKey, Png))).StatusCode);
        await client.SendAsync(Admin(HttpMethod.Post, $"/api/v1/api-sources/{source.Id}/api-key/revoke-previous"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(await Upload(source.Path, source.ApiKey, Png))).StatusCode);
    }

    [Fact]
    public async Task Page_limit_and_rate_limit_come_from_configuration()
    {
        var client = Client(new Dictionary<string, string?>
        {
            ["ApiIntake:MaxPagesPerDocument"] = "2",
            ["ApiIntake:RateLimits:PerSourcePerMinute"] = "2"
        });
        var source = await CreateSourceAsync(client);
        var tooMany = await client.SendAsync(await Upload(source.Path, source.ApiKey, Pdf(3), "long.pdf"));
        Assert.Equal((HttpStatusCode)422, tooMany.StatusCode);
        Assert.Equal("PageLimitExceeded", await CodeOf(tooMany));
        // The limit counts per clock minute, and a slow run can cross into the next one, so send until the limit answers.
        var limited = await client.SendAsync(await Upload(source.Path, source.ApiKey, Png));
        for (var sent = 1; sent < 10 && limited.StatusCode == HttpStatusCode.Accepted; sent++)
        {
            limited = await client.SendAsync(await Upload(source.Path, source.ApiKey, Png));
        }

        Assert.Equal((HttpStatusCode)429, limited.StatusCode);
        Assert.True(limited.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task Deleted_source_stops_working()
    {
        var client = Client();
        var source = await CreateSourceAsync(client);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(Admin(HttpMethod.Delete, $"/api/v1/api-sources/{source.Id}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(await Upload(source.Path, source.ApiKey, Png))).StatusCode);
    }

    // ---------- status and quota (SRV-11) ----------

    [Fact]
    public async Task Status_is_visible_only_to_the_source_that_received_the_document()
    {
        var client = Client();
        var source = await CreateSourceAsync(client);
        var other = await CreateSourceAsync(client);
        var accepted = await JsonOf(await client.SendAsync(await Upload(source.Path, source.ApiKey, Png, externalReference: "INV-9")));
        var statusUrl = accepted.GetProperty("statusUrl").GetString()!;

        var request = new HttpRequestMessage(HttpMethod.Get, statusUrl);
        request.Headers.Add("X-Api-Key", source.ApiKey);
        var status = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        var json = await JsonOf(status);
        Assert.Contains(json.GetProperty("status").GetString(), new[] { "Queued", "Processing", "InReview", "Completed", "Rejected", "Failed" });
        Assert.Equal("INV-9", json.GetProperty("externalReference").GetString());

        var foreign = new HttpRequestMessage(HttpMethod.Get, statusUrl.Replace(source.Path, other.Path, StringComparison.Ordinal));
        foreign.Headers.Add("X-Api-Key", other.ApiKey);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(foreign)).StatusCode);
    }

    [Fact]
    public async Task Monthly_page_limit_blocks_after_it_is_reached()
    {
        var client = Client(new Dictionary<string, string?> { ["ApiIntake:Quota:MonthlyPageLimit"] = "1" });
        var source = await CreateSourceAsync(client);
        // The first upload is accepted unless this tenant already used a page this month (shared database); either way the second is refused.
        await client.SendAsync(await Upload(source.Path, source.ApiKey, Png));
        var blocked = await client.SendAsync(await Upload(source.Path, source.ApiKey, Png));
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal("QuotaExceeded", await CodeOf(blocked));
    }
}
