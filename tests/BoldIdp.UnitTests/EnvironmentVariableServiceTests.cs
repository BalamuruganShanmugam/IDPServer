using System.Security.Cryptography;
using BoldIdp.Application.Integrations;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Integrations;
using BoldIdp.Infrastructure.Repositories;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class EnvironmentVariableServiceTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private readonly InMemoryEnvironmentVariableRepository _variables = new();
    private readonly InMemoryIntegrationDestinationRepository _destinations = new();
    private readonly EnvironmentVariableService _service;

    public EnvironmentVariableServiceTests()
    {
        _service = new EnvironmentVariableService(
            _variables, _destinations, new AesGcmSecretProtector(RandomNumberGenerator.GetBytes(32)));
    }

    [Fact]
    public async Task Upsert_stores_value_encrypted_and_resolve_returns_plaintext()
    {
        var saved = await _service.UpsertAsync(Tenant, "SAP_PASSWORD", "hunter2", "SAP login", "admin");

        Assert.DoesNotContain("hunter2", saved.EncryptedValue);
        Assert.Equal("hunter2", await _service.ResolveAsync(Tenant, "SAP_PASSWORD"));
    }

    [Fact]
    public async Task Upsert_existing_name_replaces_value_without_duplicating()
    {
        await _service.UpsertAsync(Tenant, "API_KEY", "old", null, "admin");
        await _service.UpsertAsync(Tenant, "API_KEY", "new", null, "admin");

        Assert.Single(await _service.ListAsync(Tenant));
        Assert.Equal("new", await _service.ResolveAsync(Tenant, "API_KEY"));
    }

    [Fact]
    public async Task Upsert_rejects_invalid_name_and_empty_value()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.UpsertAsync(Tenant, "bad name", "v", null, "admin"));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.UpsertAsync(Tenant, "OK_NAME", "", null, "admin"));
    }

    [Fact]
    public async Task Variables_are_isolated_per_tenant()
    {
        await _service.UpsertAsync(Tenant, "DB_PASSWORD", "secret", null, "admin");

        Assert.Null(await _service.ResolveAsync(Guid.NewGuid(), "DB_PASSWORD"));
        Assert.Empty(await _service.ListAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Delete_is_blocked_while_a_destination_references_the_variable()
    {
        var saved = await _service.UpsertAsync(Tenant, "DB_PASSWORD", "secret", null, "admin");
        await _destinations.CreateAsync(new IntegrationDestination
        {
            TenantId = Tenant,
            Name = "Warehouse DB",
            ConfigurationJson = "{\"password\":\"env:DB_PASSWORD\"}",
        });

        var result = await _service.DeleteAsync(Tenant, saved.Id);

        Assert.Equal(EnvironmentVariableDeleteOutcome.InUse, result.Outcome);
        Assert.Equal(new[] { "Warehouse DB" }, result.ReferencedBy);
        Assert.Equal("secret", await _service.ResolveAsync(Tenant, "DB_PASSWORD"));
    }

    [Fact]
    public async Task Delete_ignores_references_to_longer_names_with_the_same_prefix()
    {
        var saved = await _service.UpsertAsync(Tenant, "DB", "x", null, "admin");
        await _destinations.CreateAsync(new IntegrationDestination
        {
            TenantId = Tenant,
            Name = "Other",
            CredentialPath = "env:DB_PASSWORD",
        });

        var result = await _service.DeleteAsync(Tenant, saved.Id);

        Assert.Equal(EnvironmentVariableDeleteOutcome.Deleted, result.Outcome);
    }

    [Fact]
    public async Task Delete_is_blocked_while_the_AI_settings_use_the_variable()
    {
        var ai = new BoldIdp.Infrastructure.Ai.InMemoryAiSettingsRepository();
        var service = new EnvironmentVariableService(_variables, _destinations, new AesGcmSecretProtector(RandomNumberGenerator.GetBytes(32)), ai);
        var saved = await service.UpsertAsync(Tenant, "OPENAI_KEY", "secret", null, "admin");
        var settings = BoldIdp.Domain.Ai.TenantAiSettings.CreateDefault(Tenant);
        settings.ApiKeyReference = "env:OPENAI_KEY";
        await ai.SaveAsync(settings);

        Assert.Equal(new[] { "AI settings" }, (await service.DeleteAsync(Tenant, saved.Id)).ReferencedBy);

        settings.ApiKeyReference = string.Empty;
        await ai.SaveAsync(settings);
        Assert.Equal(EnvironmentVariableDeleteOutcome.Deleted, (await service.DeleteAsync(Tenant, saved.Id)).Outcome);
    }

    [Fact]
    public async Task Delete_succeeds_when_unreferenced_and_reports_not_found_afterwards()
    {
        var saved = await _service.UpsertAsync(Tenant, "UNUSED", "x", null, "admin");

        Assert.Equal(EnvironmentVariableDeleteOutcome.Deleted, (await _service.DeleteAsync(Tenant, saved.Id)).Outcome);
        Assert.Equal(EnvironmentVariableDeleteOutcome.NotFound, (await _service.DeleteAsync(Tenant, saved.Id)).Outcome);
    }
}
