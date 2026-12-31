using BoldIdp.Application;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.Exports;
using BoldIdp.Application.Integrations;
using BoldIdp.Domain.Integrations;
using Microsoft.Extensions.DependencyInjection;

namespace BoldIdp.Hosting;

internal sealed class DestinationsGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.Destinations)), IBoldIdpDestinations
{
    public Task<IReadOnlyList<IntegrationDestinationResponse>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).ListAsync(call.CancellationToken), cancellationToken);

    public Task<IReadOnlyList<IntegrationDestinationResponse>> ListByTypeAsync(BoldIdpCaller caller, string destinationType, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).ListByTypeAsync(destinationType, call.CancellationToken), cancellationToken);

    public Task<IntegrationDestinationResponse> GetAsync(BoldIdpCaller caller, Guid destinationId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).GetAsync(destinationId, call.CancellationToken), cancellationToken);

    public Task<IntegrationDestinationResponse> CreateAsync(BoldIdpCaller caller, CreateIntegrationDestinationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).CreateAsync(Given(request), UserName(call), call.CancellationToken), cancellationToken);

    public Task<IntegrationDestinationResponse> UpdateAsync(BoldIdpCaller caller, Guid destinationId, UpdateIntegrationDestinationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).UpdateAsync(destinationId, Given(request), UserName(call), call.CancellationToken), cancellationToken);

    public Task<int> CountWaitingExportsAsync(BoldIdpCaller caller, Guid destinationId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).CountWaitingExportsAsync(destinationId, call.CancellationToken), cancellationToken);

    public Task DeleteAsync(BoldIdpCaller caller, Guid destinationId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            await Service(call).DeleteAsync(destinationId, call.CancellationToken);
            return true;
        }, cancellationToken);

    public Task<TestIntegrationDestinationResponse> TestAsync(BoldIdpCaller caller, Guid destinationId, TestIntegrationDestinationRequest? request = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).TestAsync(destinationId, request, call.CancellationToken), cancellationToken);

    public Task<TestIntegrationDestinationResponse> TestUnsavedAsync(BoldIdpCaller caller, AdHocDestinationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).TestUnsavedAsync(Given(request), call.CancellationToken), cancellationToken);

    public Task<TestIntegrationDestinationResponse> SendSampleAsync(BoldIdpCaller caller, AdHocDestinationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).SendSampleAsync(Given(request), call.CancellationToken), cancellationToken);

    public Task<IReadOnlyList<ApprovedDocument>> ListPreviewDocumentsAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => call.Services.GetRequiredService<ApprovedDocuments>().ListAsync(call.CancellationToken), cancellationToken);

    public Task<ApprovedDocumentValues> GetPreviewValuesAsync(BoldIdpCaller caller, Guid documentId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => await call.Services.GetRequiredService<ApprovedDocuments>().GetAsync(documentId, call.CancellationToken)
            ?? throw new BoldIdpNotFoundException("No approved document was found."), cancellationToken);

    public Task<IReadOnlyList<DatabaseColumn>> DiscoverColumnsAsync(BoldIdpCaller caller, AdHocDestinationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).DiscoverColumnsAsync(Given(request), call.CancellationToken), cancellationToken);

    public Task<IReadOnlyList<DatabaseTableSummary>> ListTablesAsync(BoldIdpCaller caller, AdHocDestinationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).ListTablesAsync(Given(request), call.CancellationToken), cancellationToken);

    public Task<DestinationOperationsService.DatabaseInspection> InspectTablesAsync(BoldIdpCaller caller, AdHocDestinationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).InspectTablesAsync(Given(request), call.CancellationToken), cancellationToken);

    public Task<IReadOnlyList<LocalInboxDelivery>> ListInboxAsync(BoldIdpCaller caller, Guid destinationId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).ListInboxAsync(destinationId, call.CancellationToken), cancellationToken);

    public Task<ManualDeliveryResponse> DeliverAsync(BoldIdpCaller caller, Guid destinationId, IReadOnlyList<Guid> documentIds, CancellationToken cancellationToken = default) =>
        RunAsync(caller, call => Service(call).DeliverAsync(destinationId, new ManualDeliveryRequest { DocumentIds = Given(documentIds) }, call.CancellationToken), cancellationToken);

    public Task<IReadOnlyList<string>> ListTypesAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, _ => Task.FromResult<IReadOnlyList<string>>(Enum.GetNames<IntegrationDestinationType>()), cancellationToken);

    public Task<IReadOnlyList<string>> ListDeliveryModesAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync(caller, _ => Task.FromResult<IReadOnlyList<string>>(Enum.GetNames<DeliveryMode>()), cancellationToken);

    private static DestinationService Service(Call call) => call.Services.GetRequiredService<DestinationService>();
}

internal sealed class EnvironmentVariablesGroup(BoldIdpRuntime runtime) : Group(runtime, nameof(IBoldIdpClient.EnvironmentVariables)), IBoldIdpEnvironmentVariables
{
    public Task<IReadOnlyList<EnvironmentVariableDto>> ListAsync(BoldIdpCaller caller, CancellationToken cancellationToken = default) =>
        RunAsync<IReadOnlyList<EnvironmentVariableDto>>(caller, async call =>
            (await Service(call).ListAsync(Tenant(call), call.CancellationToken)).Select(EnvironmentVariableDto.From).ToList(), cancellationToken);

    public Task<EnvironmentVariableDto> SaveAsync(BoldIdpCaller caller, string name, string value, string? description = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            if (string.IsNullOrWhiteSpace(name)) throw Invalid(nameof(name), "Variable name is required.");
            if (string.IsNullOrEmpty(value)) throw Invalid(nameof(value), "Variable value is required.");
            if (!EnvironmentVariable.IsValidName(name)) throw Invalid(nameof(name), "Name must be upper case letters, digits and underscores, starting with a letter.");
            return EnvironmentVariableDto.From(await Service(call).UpsertAsync(Tenant(call), name, value, description, UserName(call), call.CancellationToken));
        }, cancellationToken);

    public Task<EnvironmentVariableDto> UpdateAsync(BoldIdpCaller caller, Guid variableId, string? value = null, string? description = null, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call => EnvironmentVariableDto.From(
            await Service(call).UpdateAsync(Tenant(call), variableId, value, description, UserName(call), call.CancellationToken) ?? throw NoVariable()), cancellationToken);

    public Task DeleteAsync(BoldIdpCaller caller, Guid variableId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, async call =>
        {
            var result = await Service(call).DeleteAsync(Tenant(call), variableId, call.CancellationToken);
            return result.Outcome switch
            {
                EnvironmentVariableDeleteOutcome.NotFound => throw NoVariable(),
                EnvironmentVariableDeleteOutcome.InUse => throw new BoldIdpConflictException(result.InUseMessage),
                _ => true
            };
        }, cancellationToken);

    private static EnvironmentVariableService Service(Call call) => call.Services.GetRequiredService<EnvironmentVariableService>();

    private static Guid Tenant(Call call) => call.Services.GetRequiredService<ITenantProvider>().GetTenantId();

    private static BoldIdpNotFoundException NoVariable() => new("The environment variable was not found.");
}
