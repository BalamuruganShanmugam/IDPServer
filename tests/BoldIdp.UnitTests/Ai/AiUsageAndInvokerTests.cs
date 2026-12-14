using System.Security.Cryptography;
using BoldIdp.Application;
using BoldIdp.Application.Ai;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Ai;
using BoldIdp.Infrastructure.Ai;
using BoldIdp.Infrastructure.Identity;
using BoldIdp.Infrastructure.Integrations;
using BoldIdp.Infrastructure.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests.Ai;

public sealed class AiUsageAndInvokerTests
{
    private static readonly AdminActor Admin = new(null, "Admin");
    private static readonly AiJsonRequest Request = new("Pick a value.", "[L1] Invoice No INV234", "fields", """{"type":"object"}""");

    private readonly InMemoryAiSettingsRepository _settings = new();
    private readonly InMemoryAiUsageRepository _usageRows = new();
    private readonly AesGcmSecretProtector _protector = new(RandomNumberGenerator.GetBytes(32));
    private readonly FakeAiClient _client = new();
    private readonly FixedAiClock _clock = new();
    private readonly AiSettingsService _settingsService;
    private readonly AiUsageService _usage;
    private readonly AiInvoker _invoker;

    public AiUsageAndInvokerTests()
    {
        var tenant = new DefaultTenantProvider();
        var variables = new InMemoryEnvironmentVariableRepository();
        _settingsService = new AiSettingsService(
            _settings, variables, _protector, new SecretResolver(variables, _protector), _client,
            new AdminAuditLog(new InMemoryAdminAuditEventRepository(), tenant, _clock, NullLogger<AdminAuditLog>.Instance), tenant, _clock);
        _usage = new AiUsageService(_usageRows, tenant, _clock);
        _invoker = new AiInvoker(_settings, _settingsService, _client, _usage, tenant);
    }

    private async Task TurnOnAsync()
    {
        var request = new SaveAiSettingsRequest(true, "OpenRouter", null, null, "vendor/model", "sk-live");
        await _settingsService.TestAsync(request, Admin);
        await _settingsService.SaveAsync(request, Admin);
        _client.Calls.Clear();
    }

    [Fact]
    public async Task Invoker_does_nothing_when_AI_is_off()
    {
        var result = await _invoker.CompleteJsonAsync(Request);

        Assert.False(result.Success);
        Assert.Equal(AiFailure.NotConfigured, result.Failure);
        Assert.Equal(AiSettingsMessages.AiOff, result.Message);
        Assert.Empty(_client.Calls);
        Assert.False(await _invoker.IsEnabledAsync());
        Assert.Empty(await _usage.ListAsync(null, null));
    }

    [Fact]
    public async Task Invoker_calls_with_the_saved_connection_and_counts_the_call()
    {
        await TurnOnAsync();
        _client.Returns(AiCompletionResult.Ok("""{"x":1}""", 1000, 40));

        var result = await _invoker.CompleteJsonAsync(Request);

        Assert.True(result.Success);
        var (connection, request) = Assert.Single(_client.Calls);
        Assert.Equal("sk-live", connection.ApiKey);
        Assert.Equal("vendor/model", connection.Model);
        Assert.Same(Request, request);
        var row = Assert.Single(await _usage.ListAsync(null, null));
        Assert.Equal(new AiUsageDto(new DateOnly(2026, 12, 14), "OpenRouter", "vendor/model", 1, 1000, 40, 0), row);
    }

    [Fact]
    public async Task Failures_are_counted_and_test_calls_are_not()
    {
        await TurnOnAsync();
        _client.Returns(AiCompletionResult.Fail(AiFailure.Timeout, "Timed out.")).Returns(AiCompletionResult.Ok("{}", 10, 2));

        await _invoker.CompleteJsonAsync(Request);
        await _invoker.CompleteJsonAsync(Request);

        var row = Assert.Single(await _usage.ListAsync(null, null));
        Assert.Equal(2, row.Calls);
        Assert.Equal(1, row.Failures);
        Assert.Equal(10, row.InputTokens);
    }

    [Fact]
    public async Task Usage_is_kept_per_day_and_the_default_range_is_the_last_30_days()
    {
        await _usageRows.AddAsync(DefaultTenant.Id, new DateOnly(2026, 11, 14), AiProvider.OpenRouter, "m", 5, 1, false);
        await _usageRows.AddAsync(DefaultTenant.Id, new DateOnly(2026, 11, 15), AiProvider.OpenRouter, "m", 5, 1, false);
        await _usageRows.AddAsync(DefaultTenant.Id, new DateOnly(2026, 12, 14), AiProvider.OpenRouter, "m", 5, 1, false);
        await _usageRows.AddAsync(Guid.NewGuid(), new DateOnly(2026, 12, 14), AiProvider.OpenRouter, "m", 5, 1, false);

        var rows = await _usage.ListAsync(null, null);

        Assert.Equal(new[] { new DateOnly(2026, 11, 15), new DateOnly(2026, 12, 14) }, rows.Select(r => r.Day).ToArray());
    }

    [Fact]
    public async Task Usage_range_must_be_1_to_366_days()
    {
        await Assert.ThrowsAsync<AiSettingsValidationException>(() => _usage.ListAsync(new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 1)));
        await Assert.ThrowsAsync<AiSettingsValidationException>(() => _usage.ListAsync(new DateOnly(2025, 1, 1), new DateOnly(2026, 12, 1)));
        Assert.Empty(await _usage.ListAsync(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)));
    }
}
