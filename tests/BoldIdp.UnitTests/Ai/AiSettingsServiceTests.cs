using System.Security.Cryptography;
using System.Text.Json;
using BoldIdp.Application;
using BoldIdp.Application.Ai;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Ai;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Ai;
using BoldIdp.Infrastructure.Identity;
using BoldIdp.Infrastructure.Integrations;
using BoldIdp.Infrastructure.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests.Ai;

public sealed class AiSettingsServiceTests
{
    private const string Key = "sk-or-test-1234567890";
    private static readonly AdminActor Admin = new(Guid.NewGuid(), "Asha Admin");

    private readonly InMemoryAiSettingsRepository _repository = new();
    private readonly InMemoryEnvironmentVariableRepository _variables = new();
    private readonly InMemoryAdminAuditEventRepository _auditEvents = new();
    private readonly AesGcmSecretProtector _protector = new(RandomNumberGenerator.GetBytes(32));
    private readonly FakeAiClient _client = new();
    private readonly FixedAiClock _clock = new();
    private readonly AiSettingsService _service;

    public AiSettingsServiceTests()
    {
        var tenant = new DefaultTenantProvider();
        _service = new AiSettingsService(
            _repository, _variables, _protector, new SecretResolver(_variables, _protector), _client,
            new AdminAuditLog(_auditEvents, tenant, _clock, NullLogger<AdminAuditLog>.Instance), tenant, _clock);
    }

    private static SaveAiSettingsRequest OpenRouter(bool enabled = false, string? key = Key, string model = "vendor/model-a") =>
        new(enabled, "OpenRouter", null, null, model, key);

    private async Task<IReadOnlyList<AdminAuditEvent>> AuditAsync() =>
        (await _auditEvents.ListAsync(DefaultTenant.Id, null, 1, 100)).Items;

    [Fact]
    public async Task New_tenant_has_AI_off_with_the_OpenRouter_preset_and_no_key()
    {
        var dto = await _service.GetAsync();

        Assert.False(dto.Enabled);
        Assert.Equal("OpenRouter", dto.Provider);
        Assert.Equal("https://openrouter.ai/api/v1", dto.BaseUrl);
        Assert.False(dto.HasApiKey);
        Assert.Null(dto.LastTest);
        Assert.Equal(new[] { "OpenRouter", "OpenAI", "AzureOpenAI", "Gemini", "Custom" }, dto.Providers.Select(p => p.Id).ToArray());
        Assert.All(dto.Providers, p => Assert.True(p.Available));
    }

    [Fact]
    public async Task Saving_with_AI_off_needs_no_model_or_key()
    {
        var dto = await _service.SaveAsync(new SaveAiSettingsRequest(false, "OpenAI", null, null, null, null), Admin);

        Assert.False(dto.Enabled);
        Assert.Equal("https://api.openai.com/v1", dto.BaseUrl);
    }

    [Fact]
    public async Task Turning_on_without_a_passed_test_is_refused()
    {
        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(() => _service.SaveAsync(OpenRouter(enabled: true), Admin));

        Assert.Equal(AiSettingsMessages.TestBeforeTurningOn, ex.Message);
        Assert.Null(await _repository.GetAsync(DefaultTenant.Id));
    }

    [Fact]
    public async Task Test_then_turn_on_with_the_same_values_succeeds_and_the_key_is_never_returned()
    {
        var test = await _service.TestAsync(OpenRouter(), Admin);
        Assert.True(test.Success);
        Assert.Equal("Connected to OpenRouter (vendor/model-a).", test.Message);

        var dto = await _service.SaveAsync(OpenRouter(enabled: true), Admin);

        Assert.True(dto.Enabled);
        Assert.True(dto.HasApiKey);
        Assert.True(dto.LastTest!.Success);
        Assert.True(dto.LastTest.MatchesCurrentSettings);
        Assert.DoesNotContain(Key, JsonSerializer.Serialize(dto));
        var stored = await _repository.GetAsync(DefaultTenant.Id);
        Assert.DoesNotContain(Key, stored!.EncryptedApiKey);
        Assert.Equal(Key, _protector.Unprotect(stored.EncryptedApiKey));
    }

    [Fact]
    public async Task Test_sends_the_fixed_sample_to_the_chosen_model_with_the_key()
    {
        await _service.TestAsync(OpenRouter(), Admin);

        var (connection, request) = Assert.Single(_client.Calls);
        Assert.Equal(AiProvider.OpenRouter, connection.Provider);
        Assert.Equal("https://openrouter.ai/api/v1", connection.BaseUrl);
        Assert.Equal("vendor/model-a", connection.Model);
        Assert.Equal(Key, connection.ApiKey);
        Assert.Same(AiSettingsService.TestRequest, request);
    }

    [Fact]
    public async Task Changing_the_model_while_on_needs_a_new_test()
    {
        await _service.TestAsync(OpenRouter(), Admin);
        await _service.SaveAsync(OpenRouter(enabled: true), Admin);

        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(
            () => _service.SaveAsync(OpenRouter(enabled: true, key: null, model: "vendor/model-b"), Admin));

        Assert.Equal(AiSettingsMessages.TestBeforeTurningOn, ex.Message);
    }

    [Fact]
    public async Task Saved_key_is_kept_when_the_key_field_is_left_empty()
    {
        await _service.TestAsync(OpenRouter(), Admin);
        await _service.SaveAsync(OpenRouter(enabled: true), Admin);

        var dto = await _service.SaveAsync(OpenRouter(enabled: true, key: ""), Admin);

        Assert.True(dto.Enabled);
        Assert.True(dto.HasApiKey);
    }

    [Fact]
    public async Task Clear_key_removes_it_and_AI_cannot_stay_on()
    {
        await _service.TestAsync(OpenRouter(), Admin);
        await _service.SaveAsync(OpenRouter(enabled: true), Admin);

        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(
            () => _service.SaveAsync(OpenRouter(enabled: true, key: null) with { ClearApiKey = true }, Admin));
        Assert.Contains(ex.Errors, e => e.Message == AiSettingsMessages.EnterApiKey);

        var off = await _service.SaveAsync(OpenRouter(enabled: false, key: null) with { ClearApiKey = true }, Admin);
        Assert.False(off.HasApiKey);
    }

    [Fact]
    public async Task Failed_test_returns_the_reason_and_AI_cannot_be_turned_on()
    {
        _client.Returns(AiCompletionResult.Fail(AiFailure.Auth, "Invalid API key."));

        var test = await _service.TestAsync(OpenRouter(), Admin);

        Assert.False(test.Success);
        Assert.Equal("Invalid API key.", test.Message);
        await Assert.ThrowsAsync<AiSettingsValidationException>(() => _service.SaveAsync(OpenRouter(enabled: true), Admin));
        var dto = await _service.GetAsync();
        Assert.False(dto.LastTest!.Success);
    }

    [Fact]
    public async Task Test_fails_when_the_model_does_not_answer_ok_true()
    {
        _client.Returns(AiCompletionResult.Ok("""{"ok":false}""", 1, 1));

        var test = await _service.TestAsync(OpenRouter(), Admin);

        Assert.False(test.Success);
        Assert.Equal("The model did not return the expected JSON.", test.Message);
    }

    [Theory]
    [InlineData(null, AiSettingsMessages.ChooseProvider)]
    [InlineData("Watson", AiSettingsMessages.ChooseProvider)]
    [InlineData("2", AiSettingsMessages.ChooseProvider)]
    public async Task Provider_must_be_a_known_available_one(string? provider, string message)
    {
        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(
            () => _service.TestAsync(new SaveAiSettingsRequest(false, provider, "https://x.example", "dep", "m", Key), Admin));

        Assert.Contains(ex.Errors, e => e.Field == "provider" && e.Message == message);
        Assert.Empty(_client.Calls);
    }

    [Fact]
    public async Task Test_needs_a_model_and_a_key()
    {
        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(
            () => _service.TestAsync(new SaveAiSettingsRequest(false, "OpenRouter", null, null, " ", null), Admin));

        Assert.Contains(ex.Errors, e => e.Field == "model" && e.Message == AiSettingsMessages.EnterModel);
        Assert.Contains(ex.Errors, e => e.Field == "apiKey" && e.Message == AiSettingsMessages.EnterApiKey);
    }

    [Theory]
    [InlineData("vendor/model a")]
    [InlineData("x\ty")]
    public async Task Model_names_with_spaces_are_refused(string model)
    {
        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(() => _service.SaveAsync(OpenRouter(model: model), Admin));

        Assert.Contains(ex.Errors, e => e.Message == AiSettingsMessages.InvalidModel);
    }

    [Fact]
    public async Task Custom_server_needs_a_URL_but_no_key_and_may_use_http()
    {
        var missing = await Assert.ThrowsAsync<AiSettingsValidationException>(
            () => _service.TestAsync(new SaveAiSettingsRequest(false, "Custom", "", null, "llama3", null), Admin));
        Assert.Contains(missing.Errors, e => e.Message == AiSettingsMessages.EnterServerUrl);

        var test = await _service.TestAsync(new SaveAiSettingsRequest(false, "Custom", "http://10.0.0.5:8000/v1", null, "llama3", null), Admin);

        Assert.True(test.Success);
        Assert.Equal("http://10.0.0.5:8000/v1", _client.Calls.Single().Connection.BaseUrl);
        Assert.Equal(string.Empty, _client.Calls.Single().Connection.ApiKey);
    }

    [Theory]
    [InlineData("ftp://server/v1")]
    [InlineData("not a url")]
    [InlineData("https://server/v1?key=1")]
    [InlineData("https://user:pass@server/v1")]
    public async Task Custom_URL_must_be_a_plain_http_or_https_address(string url)
    {
        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(
            () => _service.SaveAsync(new SaveAiSettingsRequest(false, "Custom", url, null, "m", null), Admin));

        Assert.Contains(ex.Errors, e => e.Field == "baseUrl" && e.Message == AiSettingsMessages.InvalidServerUrl);
    }

    [Fact]
    public async Task Preset_providers_ignore_a_URL_sent_by_the_client()
    {
        await _service.TestAsync(new SaveAiSettingsRequest(false, "OpenAI", "https://evil.example/v1", null, "m", Key), Admin);

        Assert.Equal("https://api.openai.com/v1", _client.Calls.Single().Connection.BaseUrl);
    }

    [Fact]
    public async Task Env_reference_must_exist_and_its_value_is_used()
    {
        var missing = await Assert.ThrowsAsync<AiSettingsValidationException>(() => _service.TestAsync(OpenRouter(key: "env:OPENROUTER_KEY"), Admin));
        Assert.Contains(missing.Errors, e => e.Message == "Environment variable OPENROUTER_KEY was not found.");

        await _variables.CreateAsync(new EnvironmentVariable { TenantId = DefaultTenant.Id, Name = "OPENROUTER_KEY", EncryptedValue = _protector.Protect("sk-from-env") });
        var test = await _service.TestAsync(OpenRouter(key: "env:OPENROUTER_KEY"), Admin);
        var dto = await _service.SaveAsync(OpenRouter(enabled: true, key: "env:OPENROUTER_KEY"), Admin);

        Assert.True(test.Success);
        Assert.Equal("sk-from-env", _client.Calls.Single().Connection.ApiKey);
        Assert.Equal("env:OPENROUTER_KEY", dto.ApiKeyReference);
        Assert.Equal(string.Empty, (await _repository.GetAsync(DefaultTenant.Id))!.EncryptedApiKey);
    }

    [Theory]
    [InlineData("env:lower")]
    [InlineData("ENV:UPPER")]
    [InlineData("env:")]
    public async Task Badly_formed_env_reference_is_refused(string reference)
    {
        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(() => _service.SaveAsync(OpenRouter(key: reference), Admin));

        Assert.Contains(ex.Errors, e => e.Message == AiSettingsMessages.InvalidKeyReference);
    }

    [Fact]
    public async Task Save_and_test_are_audited_without_the_key()
    {
        _client.Returns(AiCompletionResult.Fail(AiFailure.Auth, "Invalid API key."));
        await _service.TestAsync(OpenRouter(), Admin);
        await _service.SaveAsync(OpenRouter(), Admin);

        var events = await AuditAsync();

        Assert.Contains(events, e => e.Action == AdminAuditActions.AiConnectionTested && e.Details == "Failed: Invalid API key.");
        var saved = Assert.Single(events, e => e.Action == AdminAuditActions.AiSettingsUpdated);
        Assert.Equal("AI: Off; Provider: OpenRouter; Model: vendor/model-a; API key: changed; Masking: Off", saved.Details);
        Assert.Equal(AdminAuditCategories.Security, saved.Category);
        Assert.Equal("Asha Admin", saved.ActorName);
        Assert.All(events, e => Assert.DoesNotContain(Key, e.Details ?? string.Empty));
    }

    [Fact]
    public async Task Unreadable_saved_key_is_reported_not_thrown()
    {
        await _repository.SaveAsync(new TenantAiSettings
        {
            TenantId = DefaultTenant.Id,
            Provider = AiProvider.OpenRouter,
            BaseUrl = "https://openrouter.ai/api/v1",
            Model = "m",
            EncryptedApiKey = new AesGcmSecretProtector(RandomNumberGenerator.GetBytes(32)).Protect("other"),
        });

        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(() => _service.TestAsync(OpenRouter(key: null, model: "m"), Admin));
        Assert.Contains(ex.Errors, e => e.Message == AiSettingsMessages.KeyNotReadable);

        var dto = await _service.GetAsync();
        Assert.True(dto.HasApiKey);
    }

    [Fact]
    public async Task Masking_is_off_by_default_and_saved_without_a_new_test()
    {
        var initial = await _service.GetAsync();
        Assert.Equal("Off", initial.Masking);
        Assert.Contains("Aadhaar", initial.AvailableMaskingCategories);

        await _service.TestAsync(OpenRouter(), Admin);
        await _service.SaveAsync(OpenRouter(enabled: true), Admin);
        var dto = await _service.SaveAsync(OpenRouter(enabled: true, key: null) with { Masking = "Selected", MaskingCategories = ["pan", "Email"], KeepLastFourDigits = true }, Admin);

        Assert.True(dto.Enabled);
        Assert.Equal("Selected", dto.Masking);
        Assert.Equal(new[] { "Pan", "Email" }, dto.MaskingCategories);
        Assert.True(dto.KeepLastFourDigits);
        var stored = await _repository.GetAsync(DefaultTenant.Id);
        Assert.Equal(AiMaskingMode.Selected, stored!.MaskingMode);
        Assert.Contains((await AuditAsync()), e => e.Details!.EndsWith("Masking: Selected (Pan, Email), last four digits kept", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Masking_settings_are_kept_when_not_sent()
    {
        await _service.SaveAsync(OpenRouter() with { Masking = "All" }, Admin);

        var dto = await _service.SaveAsync(OpenRouter(), Admin);

        Assert.Equal("All", dto.Masking);
    }

    [Theory]
    [InlineData("Sometimes", null, AiSettingsMessages.InvalidMaskingMode)]
    [InlineData("1", null, AiSettingsMessages.InvalidMaskingMode)]
    [InlineData("Selected", null, AiSettingsMessages.ChooseMaskingCategory)]
    [InlineData("Selected", "Passport", "Unknown kind of value to mask: Passport.")]
    public async Task Bad_masking_settings_are_refused(string mode, string? category, string message)
    {
        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(() =>
            _service.SaveAsync(OpenRouter() with { Masking = mode, MaskingCategories = category is null ? [] : [category] }, Admin));

        Assert.Contains(ex.Errors, e => e.Message == message);
    }

    [Fact]
    public async Task Azure_needs_an_endpoint_and_deployment_but_not_a_model()
    {
        var missing = await Assert.ThrowsAsync<AiSettingsValidationException>(
            () => _service.TestAsync(new SaveAiSettingsRequest(false, "AzureOpenAI", null, null, null, Key), Admin));
        Assert.Contains(missing.Errors, e => e.Field == "baseUrl" && e.Message == AiSettingsMessages.EnterServerUrl);
        Assert.Contains(missing.Errors, e => e.Field == "deploymentName" && e.Message == AiSettingsMessages.EnterDeployment);
        Assert.DoesNotContain(missing.Errors, e => e.Field == "model");

        var test = await _service.TestAsync(new SaveAiSettingsRequest(false, "AzureOpenAI", "https://contoso.openai.azure.com", "invoice-dep", null, Key), Admin);

        Assert.True(test.Success);
        var call = Assert.Single(_client.Calls);
        Assert.Equal(AiProvider.AzureOpenAI, call.Connection.Provider);
        Assert.Equal("invoice-dep", call.Connection.Model);
        Assert.Equal("https://contoso.openai.azure.com", call.Connection.BaseUrl);
    }
}
