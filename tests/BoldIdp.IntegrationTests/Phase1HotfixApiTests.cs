using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Domain;
using BoldIdp.Domain.Reviews;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace BoldIdp.IntegrationTests;

/// <summary>Phase 1 hotfixes through the real HTTP API: the client's exact Save Draft payload (IDP-RV-001/004) and the upload logs (IDP-OB-001).</summary>
public sealed class Phase1HotfixApiTests : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly WebApplicationFactory<Program> _factory;

    public Phase1HotfixApiTests(WebApplicationFactory<Program> factory) => _factory = factory;

    /// <summary>Serilog sink: the host replaces the default logging providers with Serilog, so captured logs must come through it.</summary>
    private sealed class CapturingSink : Serilog.Core.ILogEventSink
    {
        public readonly List<(LogLevel Level, string Text)> Entries = [];

        public void Emit(Serilog.Events.LogEvent logEvent)
        {
            var level = logEvent.Level switch
            {
                Serilog.Events.LogEventLevel.Error or Serilog.Events.LogEventLevel.Fatal => LogLevel.Error,
                Serilog.Events.LogEventLevel.Warning => LogLevel.Warning,
                _ => LogLevel.Information
            };
            lock (Entries) Entries.Add((level, logEvent.RenderMessage()));
        }
    }

    private static WebApplicationFactory<Program> WithSink(WebApplicationFactory<Program> factory, CapturingSink sink) =>
        factory.WithWebHostBuilder(b => b.ConfigureServices(services => services.AddSingleton<Serilog.Core.ILogEventSink>(sink)));

    private async Task<(Review Review, Guid FieldId, Guid User)> SeedLockedAsync(WebApplicationFactory<Program>? factory = null)
    {
        factory ??= _factory;
        var field = new DocumentExtractionField { Id = Guid.NewGuid(), FieldName = "InvoiceNumber", FieldValue = "INV-1", Confidence = 0.4m, ValidationStatus = "NeedsReview" };
        var review = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), "d.pdf", "Invoice", new[] { ReviewReason.LowConfidence }, new[] { field }, DateTime.UtcNow);
        await factory.Services.GetRequiredService<IReviewRepository>().SaveAsync(review);
        var user = Guid.NewGuid();
        await PostAsync(review.Id, "lock", user, null, factory);
        return (review, field.Id, user);
    }

    private async Task<(HttpStatusCode Status, string Body)> PostAsync(Guid id, string action, Guid user, object? body, WebApplicationFactory<Program>? factory = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/reviews/{id}/{action}") { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add("X-User-Id", user.ToString());
        var response = await (factory ?? _factory).CreateClient().SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<string> RowVersionAsync(Guid id) =>
        (await _factory.CreateClient().GetAsync($"/api/v1/reviews/{id}/workspace")).Headers.ETag!.Tag.Trim('"');

    [Fact]
    public async Task The_Client_Payload_With_ReviewAction_Is_Rejected_And_Names_The_Property()
    {
        var (review, fieldId, user) = await SeedLockedAsync();

        var (status, body) = await PostAsync(review.Id, "draft", user, new
        {
            modifiedFields = new[] { new { fieldId, fieldValue = "INV-1", locationMetadata = new { }, reviewAction = "Validate" } },
            rowVersion = await RowVersionAsync(review.Id)
        });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("reviewAction", body);
        Assert.Contains("InvalidValue", body);
    }

    [Fact]
    public async Task The_Same_Payload_Using_The_Documented_Action_Property_Succeeds()
    {
        var (review, fieldId, user) = await SeedLockedAsync();

        var (status, _) = await PostAsync(review.Id, "draft", user, new
        {
            modifiedFields = new[] { new { fieldId, fieldValue = "INV-1", locationMetadata = new { }, action = "Validate" } },
            rowVersion = await RowVersionAsync(review.Id)
        });

        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task A_Missing_FieldValue_Is_A_400_And_The_Stored_Value_Is_Untouched()
    {
        var (review, fieldId, user) = await SeedLockedAsync();

        var (status, body) = await PostAsync(review.Id, "draft", user, new
        {
            modifiedFields = new[] { new { fieldId } },
            rowVersion = await RowVersionAsync(review.Id)
        });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("fieldValue", body);
        var stored = (await _factory.Services.GetRequiredService<IReviewRepository>().GetAsync(Tenant, review.Id))!;
        Assert.Equal("INV-1", stored.GetEffectiveFields().Single().FieldValue);
        Assert.Null(stored.DraftData);
    }

    [Fact]
    public async Task An_Explicit_Empty_String_Still_Clears_A_Field()
    {
        var (review, fieldId, user) = await SeedLockedAsync();

        var (status, _) = await PostAsync(review.Id, "draft", user, new
        {
            modifiedFields = new[] { new { fieldId, fieldValue = "" } },
            rowVersion = await RowVersionAsync(review.Id)
        });

        Assert.Equal(HttpStatusCode.OK, status);
        var stored = (await _factory.Services.GetRequiredService<IReviewRepository>().GetAsync(Tenant, review.Id))!;
        Assert.Equal(string.Empty, stored.GetEffectiveFields().Single().FieldValue);
    }

    [Fact]
    public async Task Approve_With_ReviewAction_Is_Rejected_The_Same_Way()
    {
        var (review, fieldId, user) = await SeedLockedAsync();

        var (status, body) = await PostAsync(review.Id, "approve", user, new
        {
            modifiedFields = new[] { new { fieldId, fieldValue = "INV-1", reviewAction = "Validate" } },
            rowVersion = await RowVersionAsync(review.Id)
        });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("reviewAction", body);
    }

    [Fact]
    public async Task A_Rejected_Request_Is_Not_Logged_As_A_Rejection()
    {
        var logs = new CapturingSink();
        using var factory = WithSink(_factory, logs);
        var (review, _, user) = await SeedLockedAsync(factory);
        var rowVersion = (await factory.CreateClient().GetAsync($"/api/v1/reviews/{review.Id}/workspace")).Headers.ETag!.Tag.Trim('"');

        var reject = await PostAsync(review.Id, "reject", user, new { reason = new string('r', 101), rowVersion } /* too long: comments are optional now, so use an over-long reason */, factory);

        Assert.Equal(HttpStatusCode.BadRequest, reject.Status);
        lock (logs.Entries)
        {
            Assert.DoesNotContain(logs.Entries, e => e.Text.StartsWith("Review rejected"));
        }
    }
}
