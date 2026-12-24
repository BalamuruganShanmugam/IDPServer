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

    private static SaveAiSettingsRequest OpenAI(bool enabled = false, string? key = Key, string model = "vendor/model-a") =>
        new(enabled, "OpenAI", null, null, model, key);

    private async Task<IReadOnlyList<AdminAuditEvent>> AuditAsync() =>
        (await _auditEvents.ListAsync(DefaultTenant.Id, null, 1, 100)).Items;

    [Fact]
    public async Task New_tenant_has_AI_off_with_the_Azure_OpenAI_preset_and_no_key()
    {
        var dto = await _service.GetAsync();

        Assert.False(dto.Enabled);
        Assert.Equal("AzureOpenAI", dto.Provider);
        Assert.Equal(string.Empty, dto.BaseUrl);
        Assert.False(dto.HasApiKey);
        Assert.Null(dto.LastTest);
        Assert.Equal(new[] { "AzureOpenAI", "OpenAI", "Gemini", "Anthropic", "Ollama", "FoundryLocal" }, dto.Providers.Select(p => p.Id).ToArray());
        Assert.All(dto.Providers, p => Assert.True(p.Available));
    }

    [Fact]
    public async Task Saving_with_AI_off_needs_no_model_or_key()
    {
        var dto = await _service.SaveAsync(new SaveAiSettingsRequest(false, "OpenAI", null, null, null, null), Admin);

        Assert.False(dto.Enabled);
        Assert.Equal(string.Empty, dto.BaseUrl);
    }

    [Fact]
    public async Task Turning_on_without_a_passed_test_is_refused()
    {
        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(() => _service.SaveAsync(OpenAI(enabled: true), Admin));

        Assert.Equal(AiSettingsMessages.TestBeforeTurningOn, ex.Message);
        Assert.Null(await _repository.GetAsync(DefaultTenant.Id));
    }

    [Fact]
    public async Task Test_then_turn_on_with_the_same_values_succeeds_and_the_key_is_never_returned()
    {
        var test = await _service.TestAsync(OpenAI(), Admin);
        Assert.True(test.Success);
        Assert.Equal("Connected to OpenAI (vendor/model-a).", test.Message);

        var dto = await _service.SaveAsync(OpenAI(enabled: true), Admin);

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
        await _service.TestAsync(OpenAI(), Admin);

        var (connection, request) = Assert.Single(_client.Calls);
        Assert.Equal(AiProvider.OpenAI, connection.Provider);
        Assert.Equal(string.Empty, connection.BaseUrl);
        Assert.Equal("vendor/model-a", connection.Model);
        Assert.Equal(Key, connection.ApiKey);
        Assert.Same(AiSettingsService.TestRequest, request);
    }

    [Fact]
    public async Task Changing_the_model_while_on_needs_a_new_test()
    {
        await _service.TestAsync(OpenAI(), Admin);
        await _service.SaveAsync(OpenAI(enabled: true), Admin);

        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(
            () => _service.SaveAsync(OpenAI(enabled: true, key: null, model: "vendor/model-b"), Admin));

        Assert.Equal(AiSettingsMessages.TestBeforeTurningOn, ex.Message);
    }

    [Fact]
    public async Task Saved_key_is_kept_when_the_key_field_is_left_empty()
    {
        await _service.TestAsync(OpenAI(), Admin);
        await _service.SaveAsync(OpenAI(enabled: true), Admin);

        var dto = await _service.SaveAsync(OpenAI(enabled: true, key: ""), Admin);

        Assert.True(dto.Enabled);
        Assert.True(dto.HasApiKey);
    }

    [Fact]
    public async Task Clear_key_removes_it_and_AI_cannot_stay_on()
    {
        await _service.TestAsync(OpenAI(), Admin);
        await _service.SaveAsync(OpenAI(enabled: true), Admin);

        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(
            () => _service.SaveAsync(OpenAI(enabled: true, key: null) with { ClearApiKey = true }, Admin));
        Assert.Contains(ex.Errors, e => e.Message == AiSettingsMessages.EnterApiKey);

        var off = await _service.SaveAsync(OpenAI(enabled: false, key: null) with { ClearApiKey = true }, Admin);
        Assert.False(off.HasApiKey);
    }

    [Fact]
    public async Task Failed_test_returns_the_reason_and_AI_cannot_be_turned_on()
    {
        _client.Returns(AiCompletionResult.Fail(AiFailure.Auth, "Invalid API key."));

        var test = await _service.TestAsync(OpenAI(), Admin);

        Assert.False(test.Success);
        Assert.Equal("Invalid API key.", test.Message);
        await Assert.ThrowsAsync<AiSettingsValidationException>(() => _service.SaveAsync(OpenAI(enabled: true), Admin));
        var dto = await _service.GetAsync();
        Assert.False(dto.LastTest!.Success);
    }

    [Fact]
    public async Task Test_fails_when_the_model_does_not_answer_ok_true()
    {
        _client.Returns(AiCompletionResult.Ok("""{"ok":false}""", 1, 1));

        var test = await _service.TestAsync(OpenAI(), Admin);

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
            () => _service.TestAsync(new SaveAiSettingsRequest(false, "OpenAI", null, null, " ", null), Admin));

        Assert.Contains(ex.Errors, e => e.Field == "model" && e.Message == AiSettingsMessages.EnterModel);
        Assert.Contains(ex.Errors, e => e.Field == "apiKey" && e.Message == AiSettingsMessages.EnterApiKey);
    }

    [Theory]
    [InlineData("vendor/model a")]
    [InlineData("x\ty")]
    public async Task Model_names_with_spaces_are_refused(string model)
    {
        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(() => _service.SaveAsync(OpenAI(model: model), Admin));

        Assert.Contains(ex.Errors, e => e.Message == AiSettingsMessages.InvalidModel);
    }

    [Fact]
    public async Task Ollama_server_needs_a_URL_but_no_key_and_may_use_http()
    {
        var missing = await Assert.ThrowsAsync<AiSettingsValidationException>(
            () => _service.TestAsync(new SaveAiSettingsRequest(false, "Ollama", "", null, "llama3", null), Admin));
        Assert.Contains(missing.Errors, e => e.Message == AiSettingsMessages.EnterServerUrl);

        var test = await _service.TestAsync(new SaveAiSettingsRequest(false, "Ollama", "http://10.0.0.5:8000/v1", null, "llama3", null), Admin);

        Assert.True(test.Success);
        Assert.Equal("http://10.0.0.5:8000/v1", _client.Calls.Single().Connection.BaseUrl);
        Assert.Equal(string.Empty, _client.Calls.Single().Connection.ApiKey);
    }

    [Theory]
    [InlineData("ftp://server/v1")]
    [InlineData("not a url")]
    [InlineData("https://server/v1?key=1")]
    [InlineData("https://user:pass@server/v1")]
    public async Task Ollama_URL_must_be_a_plain_http_or_https_address(string url)
    {
        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(
            () => _service.SaveAsync(new SaveAiSettingsRequest(false, "Ollama", url, null, "m", null), Admin));

        Assert.Contains(ex.Errors, e => e.Field == "baseUrl" && e.Message == AiSettingsMessages.InvalidServerUrl);
    }

    [Fact]
    public async Task Preset_providers_ignore_a_URL_sent_by_the_client()
    {
        await _service.TestAsync(new SaveAiSettingsRequest(false, "OpenAI", "https://evil.example/v1", null, "m", Key), Admin);

        Assert.Equal(string.Empty, _client.Calls.Single().Connection.BaseUrl);
    }

    [Fact]
    public async Task Env_reference_must_exist_and_its_value_is_used()
    {
        var missing = await Assert.ThrowsAsync<AiSettingsValidationException>(() => _service.TestAsync(OpenAI(key: "env:OPENAI_KEY"), Admin));
        Assert.Contains(missing.Errors, e => e.Message == "Environment variable OPENAI_KEY was not found.");

        await _variables.CreateAsync(new EnvironmentVariable { TenantId = DefaultTenant.Id, Name = "OPENAI_KEY", EncryptedValue = _protector.Protect("sk-from-env") });
        var test = await _service.TestAsync(OpenAI(key: "env:OPENAI_KEY"), Admin);
        var dto = await _service.SaveAsync(OpenAI(enabled: true, key: "env:OPENAI_KEY"), Admin);

        Assert.True(test.Success);
        Assert.Equal("sk-from-env", _client.Calls.Single().Connection.ApiKey);
        Assert.Equal("env:OPENAI_KEY", dto.ApiKeyReference);
        Assert.Equal(string.Empty, (await _repository.GetAsync(DefaultTenant.Id))!.EncryptedApiKey);
    }

    [Theory]
    [InlineData("env:lower")]
    [InlineData("ENV:UPPER")]
    [InlineData("env:")]
    public async Task Badly_formed_env_reference_is_refused(string reference)
    {
        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(() => _service.SaveAsync(OpenAI(key: reference), Admin));

        Assert.Contains(ex.Errors, e => e.Message == AiSettingsMessages.InvalidKeyReference);
    }

    [Fact]
    public async Task Save_and_test_are_audited_without_the_key()
    {
        _client.Returns(AiCompletionResult.Fail(AiFailure.Auth, "Invalid API key."));
        await _service.TestAsync(OpenAI(), Admin);
        await _service.SaveAsync(OpenAI(), Admin);

        var events = await AuditAsync();

        Assert.Contains(events, e => e.Action == AdminAuditActions.AiConnectionTested && e.Details == "Failed: Invalid API key.");
        var saved = Assert.Single(events, e => e.Action == AdminAuditActions.AiSettingsUpdated);
        Assert.Equal("AI: Off; Provider: OpenAI; Model: vendor/model-a; API key: changed; Masking: Off", saved.Details);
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
            Provider = AiProvider.OpenAI,
            BaseUrl = AiProviderPresets.For(AiProvider.OpenAI).DefaultBaseUrl,
            Model = "m",
            EncryptedApiKey = new AesGcmSecretProtector(RandomNumberGenerator.GetBytes(32)).Protect("other"),
        });

        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(() => _service.TestAsync(OpenAI(key: null, model: "m"), Admin));
        Assert.Contains(ex.Errors, e => e.Message == AiSettingsMessages.KeyNotReadable);

        var dto = await _service.GetAsync();
        Assert.True(dto.HasApiKey);
    }

    [Fact]
    public async Task Masking_is_off_by_default_and_turned_on_without_a_new_test()
    {
        var initial = await _service.GetAsync();
        Assert.Equal("Off", initial.Masking);

        await _service.TestAsync(OpenAI(), Admin);
        await _service.SaveAsync(OpenAI(enabled: true), Admin);
        var dto = await _service.SaveAsync(OpenAI(enabled: true, key: null) with { Masking = "on" }, Admin);

        Assert.True(dto.Enabled);
        Assert.Equal("On", dto.Masking);
        var stored = await _repository.GetAsync(DefaultTenant.Id);
        Assert.Equal(AiMaskingMode.On, stored!.MaskingMode);
        Assert.Contains((await AuditAsync()), e => e.Details!.EndsWith("Masking: On", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Masking_is_kept_when_not_sent()
    {
        await _service.SaveAsync(OpenAI() with { Masking = "On" }, Admin);

        var dto = await _service.SaveAsync(OpenAI(), Admin);

        Assert.Equal("On", dto.Masking);
    }

    [Theory]
    [InlineData("Sometimes")]
    [InlineData("1")]
    [InlineData("All")]
    [InlineData("Selected")]
    public async Task Masking_other_than_on_or_off_is_refused(string mode)
    {
        var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(() => _service.SaveAsync(OpenAI() with { Masking = mode }, Admin));

        Assert.Contains(ex.Errors, e => e.Field == "masking" && e.Message == AiSettingsMessages.InvalidMaskingMode);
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

    [Theory]
    [InlineData("Ollama", "https://other.example/v1", false)]
    [InlineData("Ollama", "https://other.example/v1", true)]
    [InlineData("OpenAI", null, false)]
    [InlineData("OpenAI", null, true)]
    public async Task A_saved_key_is_never_used_for_a_changed_server(string provider, string? url, bool reference)
    {
        await _variables.CreateAsync(new EnvironmentVariable { TenantId = DefaultTenant.Id, Name = "AI_KEY", EncryptedValue = _protector.Protect("sk-from-env") });
        await _service.SaveAsync(new SaveAiSettingsRequest(false, "Ollama", "https://first.example/v1", null, "m", reference ? "env:AI_KEY" : Key), Admin);
        var moved = new SaveAiSettingsRequest(false, provider, url, null, "m", null);

        foreach (var action in new Func<Task>[] { () => _service.SaveAsync(moved, Admin), () => _service.TestAsync(moved, Admin) })
        {
            var ex = await Assert.ThrowsAsync<AiSettingsValidationException>(action);
            Assert.Equal("The provider or server URL changed. Enter the API key again.", Assert.Single(ex.Errors, e => e.Field == "apiKey").Message);
        }

        Assert.Empty(_client.Calls);
        Assert.Equal("https://first.example/v1", (await _repository.GetAsync(DefaultTenant.Id))!.BaseUrl);

        await _service.TestAsync(moved with { ApiKey = "env:AI_KEY" }, Admin);
        Assert.Equal("sk-from-env", Assert.Single(_client.Calls).Connection.ApiKey);
    }

    [Fact]
    public async Task A_changed_server_is_accepted_when_the_saved_key_is_removed_and_a_trailing_slash_is_not_a_change()
    {
        await _service.SaveAsync(new SaveAiSettingsRequest(false, "Ollama", "https://first.example/v1", null, "m", Key), Admin);

        await _service.TestAsync(new SaveAiSettingsRequest(false, "Ollama", "https://FIRST.example/v1/", null, "m", null), Admin);
        await _service.TestAsync(new SaveAiSettingsRequest(false, "Ollama", "https://other.example/v1", null, "m", null, ClearApiKey: true), Admin);

        Assert.Equal(new[] { Key, string.Empty }, _client.Calls.Select(c => c.Connection.ApiKey).ToArray());
    }
}
