using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>S-009C API: AC-01, AC-02, AC-12, AC-13.</summary>
public sealed class EmailSourcesApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    // Set here, because a developer's own user secrets can switch the mailboxes to Live.
    public EmailSourcesApiTests(WebApplicationFactory<Program> factory) =>
        _factory = factory.WithWebHostBuilder(b => b.UseSetting("EmailIntake:ConnectorMode", "Fake"));

    private static object Gmail(string name = "Purchase orders", string account = "orders@example.com") => new
    {
        name,
        type = "Gmail",
        account,
        folder = "Inbox",
        allowedSenders = new[] { "*@fabrikam.example" },
        subjectContains = "PO",
        onlyUnread = true,
        ignoreInlineImages = true,
        afterImport = "MarkReadAndArchive",
        failedFolder = "Bold IDP - Failed",
        maxRetries = 3,
        pollIntervalMinutes = 15,
        enabled = true
    };

    private HttpRequestMessage Request(HttpMethod method, string url, object? body = null, string? permissions = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-User-Id", Guid.NewGuid().ToString());
        if (permissions is not null) request.Headers.Add("X-User-Permissions", permissions);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    private static JsonElement Data(string json)
    {
        var root = JsonDocument.Parse(json).RootElement;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var d) && d.ValueKind != JsonValueKind.Null ? d : root;
    }

    private async Task<JsonElement> CreateAsync(object body)
    {
        var response = await _factory.CreateClient().SendAsync(Request(HttpMethod.Post, "/api/v1/email-sources", body));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Data(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Create_Get_Pause_Resume_And_Delete()
    {
        var created = await CreateAsync(Gmail());
        var id = created.GetProperty("id").GetString();
        Assert.Equal("Active", created.GetProperty("status").GetString());
        Assert.Equal("Gmail", created.GetProperty("type").GetString());
        Assert.False(created.TryGetProperty("accessToken", out _));

        var client = _factory.CreateClient();
        var get = await client.SendAsync(Request(HttpMethod.Get, $"/api/v1/email-sources/{id}"));
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.DoesNotContain("fake-", await get.Content.ReadAsStringAsync());

        var paused = Data(await (await client.SendAsync(Request(HttpMethod.Post, $"/api/v1/email-sources/{id}/pause"))).Content.ReadAsStringAsync());
        Assert.Equal("Paused", paused.GetProperty("status").GetString());
        var resumed = Data(await (await client.SendAsync(Request(HttpMethod.Post, $"/api/v1/email-sources/{id}/resume"))).Content.ReadAsStringAsync());
        Assert.Equal("Active", resumed.GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(Request(HttpMethod.Delete, $"/api/v1/email-sources/{id}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Request(HttpMethod.Get, $"/api/v1/email-sources/{id}"))).StatusCode);
    }

    [Fact]
    public async Task Invalid_Source_Returns_Field_Errors()
    {
        var body = new { name = "", type = "Gmail", account = "", onlyUnread = false, afterImport = "MarkReadAndArchive", failedFolder = "", maxRetries = 2, pollIntervalMinutes = 7 };
        var response = await _factory.CreateClient().SendAsync(Request(HttpMethod.Post, "/api/v1/email-sources", body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        foreach (var field in new[] { "name", "account", "afterImport", "failedFolder", "maxRetries", "pollIntervalMinutes" })
        {
            Assert.Contains($"\"{field}\"", text);
        }
    }

    [Fact]
    public async Task Update_Keeps_Type_And_Validates()
    {
        var created = await CreateAsync(Gmail("Original", "update@example.com"));
        var id = created.GetProperty("id").GetString();
        var client = _factory.CreateClient();

        var ok = await client.SendAsync(Request(HttpMethod.Put, $"/api/v1/email-sources/{id}", Gmail("Renamed", "update@example.com")));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("Renamed", Data(await ok.Content.ReadAsStringAsync()).GetProperty("name").GetString());

        var changeType = new { name = "x", type = "Microsoft365", account = "update@example.com", mailboxAddress = "update@example.com", afterImport = "Move", importedFolder = "Processed", failedFolder = "Failed", maxRetries = 3, pollIntervalMinutes = 5 };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(Request(HttpMethod.Put, $"/api/v1/email-sources/{id}", changeType))).StatusCode);
    }

    [Fact]
    public async Task Test_Connection_Reports_Each_Check()
    {
        var response = await _factory.CreateClient().SendAsync(Request(HttpMethod.Post, "/api/v1/email-sources/test",
            new { type = "Microsoft365", account = "ap@contoso.example", mailboxAddress = "ap@contoso.example", folder = "Inbox", afterImport = "MarkReadAndMove", importedFolder = "Processed", failedFolder = "Failed" }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = Data(await response.Content.ReadAsStringAsync());
        Assert.True(data.GetProperty("succeeded").GetBoolean());
        Assert.True(data.GetProperty("checks").GetArrayLength() >= 4);
    }

    [Fact]
    public async Task Folders_Are_Listed_For_A_Signed_In_Account()
    {
        var response = await _factory.CreateClient().SendAsync(Request(HttpMethod.Get, "/api/v1/email-sources/folders?type=Gmail&account=folders@example.com"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Inbox", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Read_Needs_Integrations_Read_And_Write_Needs_Integrations_Manage()
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Request(HttpMethod.Get, "/api/v1/email-sources", permissions: "Review.Read"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Request(HttpMethod.Get, "/api/v1/email-sources", permissions: "Integrations.Read"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Request(HttpMethod.Post, "/api/v1/email-sources", Gmail(), "Integrations.Read"))).StatusCode);
    }

    [Fact]
    public async Task Activity_Is_Paged()
    {
        var response = await _factory.CreateClient().SendAsync(Request(HttpMethod.Get, "/api/v1/email-sources/activity?page=1&pageSize=500"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(100, Data(await response.Content.ReadAsStringAsync()).GetProperty("pageSize").GetInt32());
    }

    [Fact]
    public async Task Simulated_Message_Is_Delivered_In_Development()
    {
        // WebApplicationFactory runs the host as Development, where appsettings.Development.json enables simulated mail.
        var created = await CreateAsync(Gmail("Sim", "sim@example.com"));
        var body = new { from = "orders@fabrikam.example", subject = "PO 1", attachments = new[] { new { fileName = "po.pdf", contentType = "application/pdf", contentBase64 = Convert.ToBase64String(new byte[] { 37, 80, 68, 70 }), isInline = false } } };
        var response = await _factory.CreateClient().SendAsync(Request(HttpMethod.Post, $"/api/v1/email-sources/{created.GetProperty("id").GetString()}/simulated-messages", body));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("messageId", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Settings_Report_Fake_Mode_And_Real_Sign_In_Is_Refused()
    {
        var client = _factory.CreateClient();
        var settings = Data(await (await client.SendAsync(Request(HttpMethod.Get, "/api/v1/email-sources/settings"))).Content.ReadAsStringAsync());
        Assert.Equal("Fake", settings.GetProperty("connectorMode").GetString());

        var start = await client.SendAsync(Request(HttpMethod.Post, "/api/v1/email-sources/oauth/google/start", new { clientOrigin = "http://localhost:5173" }));
        Assert.Equal(HttpStatusCode.BadRequest, start.StatusCode);
    }

    [Fact]
    public async Task Callback_With_Unknown_State_Shows_A_Failure_Page()
    {
        var response = await _factory.CreateClient().GetAsync("/api/v1/email-sources/oauth/google/callback?code=x&state=unknown");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("expired", await response.Content.ReadAsStringAsync());
    }
}
