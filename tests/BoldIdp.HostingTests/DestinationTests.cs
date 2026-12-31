using System.Text.Json;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Domain.Integrations;
using BoldIdp.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static BoldIdp.HostingTests.Steps;

namespace BoldIdp.HostingTests;

/// <summary>Destinations and the secrets they use, managed by the app (SV-HOSTING AC-1, AC-4).</summary>
public sealed class DestinationTests
{
    [Fact]
    public async Task A_destination_is_created_tested_used_changed_and_deleted()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin(), "Asha");
        var destinations = app.Idp.Destinations;

        var created = await destinations.CreateAsync(admin, NewDestination("Accounting"));
        Assert.Equal(created.Id, Assert.Single(await destinations.ListAsync(admin)).Id);
        Assert.Single(await destinations.ListByTypeAsync(admin, "restwebhook"));
        Assert.Equal("Asha", (await StoredAsync(app, created.Id)).CreatedBy);
        Assert.Equal("Success", (await destinations.TestAsync(admin, created.Id)).Result);
        Assert.Equal(1, (await destinations.DeliverAsync(admin, created.Id, [Guid.NewGuid()])).DocumentCount);
        Assert.Single(await destinations.ListInboxAsync(admin, created.Id));

        var version = (await destinations.GetAsync(admin, created.Id)).Version;
        var changed = await destinations.UpdateAsync(admin, created.Id, new UpdateIntegrationDestinationRequest { Name = "Archive", Version = version });
        Assert.Equal("Archive", changed.Name);
        await Assert.ThrowsAsync<BoldIdpConflictException>(() => destinations.UpdateAsync(admin, created.Id, new UpdateIntegrationDestinationRequest { Name = "Late", Version = version }));

        Assert.Equal(0, await destinations.CountWaitingExportsAsync(admin, created.Id));
        await destinations.DeleteAsync(admin, created.Id);
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => destinations.GetAsync(admin, created.Id));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => destinations.DeleteAsync(admin, created.Id));
    }

    [Fact]
    public async Task Wrong_destinations_are_refused_with_the_server_messages()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        await app.Idp.Destinations.CreateAsync(admin, NewDestination("Accounting"));

        async Task<string> RefusedAsync(CreateIntegrationDestinationRequest request) =>
            (await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Destinations.CreateAsync(admin, request))).Message;

        Assert.Equal("Name is required", await RefusedAsync(NewDestination(" ")));
        Assert.Equal("Invalid destination type", await RefusedAsync(NewDestination("A") with { DestinationType = "Fax" }));
        Assert.Equal("Invalid authentication method", await RefusedAsync(NewDestination("A") with { AuthMethod = "Smile" }));
        Assert.Equal("Invalid credential reference", await RefusedAsync(NewDestination("A") with { CredentialRef = "Paper" }));
        Assert.Equal("Invalid delivery mode", await RefusedAsync(NewDestination("A") with { DeliveryMode = "Sometimes" }));
        Assert.StartsWith("Inline credentials are not allowed", await RefusedAsync(NewDestination("A") with { CredentialRef = "Inline" }), StringComparison.Ordinal);
        Assert.Equal("A destination with this name already exists",
            (await Assert.ThrowsAsync<BoldIdpConflictException>(() => app.Idp.Destinations.CreateAsync(admin, NewDestination("Accounting")))).Message);
        // An address inside the own network is not reachable, as in the server.
        await RefusedAsync(NewDestination("Inside", """{"url":"https://127.0.0.1:9/"}"""));
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Destinations.TestUnsavedAsync(admin, new AdHocDestinationRequest { DestinationType = "Fax", ConfigurationJson = "{}" }));
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => app.Idp.Destinations.ListTablesAsync(admin, new AdHocDestinationRequest { DestinationType = "SqlDatabase", ConfigurationJson = "{}" }));
        Assert.Single(await app.Idp.Destinations.ListAsync(admin));
    }

    [Fact]
    public async Task A_saved_secret_is_never_returned_and_stays_when_it_is_sent_blank()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        var created = await app.Idp.Destinations.CreateAsync(admin, NewDestination("Accounting", """{"mode":"local-inbox","authType":"bearer","secret":"TOPSECRET1"}"""));

        Assert.DoesNotContain("TOPSECRET1", JsonSerializer.Serialize(created), StringComparison.Ordinal);
        Assert.Contains("secret", created.SavedSecrets);
        var updated = await app.Idp.Destinations.UpdateAsync(admin, created.Id, new UpdateIntegrationDestinationRequest { ConfigurationJson = created.ConfigurationJson, Notes = "x", Version = created.Version });
        Assert.DoesNotContain("TOPSECRET1", JsonSerializer.Serialize(updated), StringComparison.Ordinal);
        Assert.Contains("TOPSECRET1", (await StoredAsync(app, created.Id)).ConfigurationJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_preview_offers_approved_documents_with_their_values()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin());
        var documentId = await UploadAsync(app, admin);
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => app.Idp.Destinations.GetPreviewValuesAsync(admin, documentId));
        await ApproveAsync(app, admin, await ReviewOfAsync(app, admin, documentId));

        Assert.Equal(documentId, Assert.Single(await app.Idp.Destinations.ListPreviewDocumentsAsync(admin)).DocumentId);
        Assert.Contains("INV-2041", (await app.Idp.Destinations.GetPreviewValuesAsync(admin, documentId)).Fields.Values);
        Assert.Contains("SFTP", await app.Idp.Destinations.ListTypesAsync(admin));
        Assert.Contains("OnApproval", await app.Idp.Destinations.ListDeliveryModesAsync(admin));
    }

    [Fact]
    public async Task An_environment_variable_is_saved_without_showing_its_value_and_kept_while_it_is_used()
    {
        await using var app = await TestApp.StartAsync();
        var admin = TestApp.Caller(BoldIdpRole.TenantAdmin(), "Asha");
        var variables = app.Idp.EnvironmentVariables;

        var saved = await variables.SaveAsync(admin, "ERP_TOKEN", "TOPSECRET1", "ERP");
        Assert.Equal("Asha", saved.CreatedBy);
        Assert.Equal("Finance", (await variables.UpdateAsync(admin, saved.Id, description: "Finance")).Description);
        await variables.UpdateAsync(admin, saved.Id, value: "TOPSECRET2");
        Assert.Equal("Finance", Assert.Single(await variables.ListAsync(admin)).Description);
        Assert.DoesNotContain("TOPSECRET", JsonSerializer.Serialize(await variables.ListAsync(admin)), StringComparison.Ordinal);
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => variables.SaveAsync(admin, "erp token", "x"));
        await Assert.ThrowsAsync<BoldIdpValidationException>(() => variables.SaveAsync(admin, "ERP_TOKEN", ""));
        await Assert.ThrowsAsync<BoldIdpNotFoundException>(() => variables.UpdateAsync(admin, Guid.NewGuid(), "x"));

        var user = await app.Idp.Destinations.CreateAsync(admin, NewDestination("Accounting", """{"mode":"local-inbox","authType":"bearer","secret":"env:ERP_TOKEN"}"""));
        Assert.Contains("Accounting", (await Assert.ThrowsAsync<BoldIdpConflictException>(() => variables.DeleteAsync(admin, saved.Id))).Message, StringComparison.Ordinal);
        await app.Idp.Destinations.DeleteAsync(admin, user.Id);
        await variables.DeleteAsync(admin, saved.Id);
        Assert.Empty(await variables.ListAsync(admin));
    }

    private static async Task<IntegrationDestination> StoredAsync(TestApp app, Guid id) =>
        (await app.Inner.GetRequiredService<IIntegrationDestinationRepository>().GetByIdAsync(id, Guid.Parse("00000000-0000-0000-0000-000000000001")))!;
}
