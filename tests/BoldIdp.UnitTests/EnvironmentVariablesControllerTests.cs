using System.Security.Cryptography;
using BoldIdp.Api.Controllers;
using BoldIdp.Application;
using BoldIdp.Application.Contracts.Integrations;
using BoldIdp.Application.Integrations;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Integrations;
using BoldIdp.Infrastructure.Repositories;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class EnvironmentVariablesControllerTests
{
    private readonly InMemoryEnvironmentVariableRepository _variables = new();
    private readonly InMemoryIntegrationDestinationRepository _destinations = new();
    private readonly EnvironmentVariablesController _controller;

    public EnvironmentVariablesControllerTests()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var protector = new AesGcmSecretProtector(key);
        var service = new EnvironmentVariableService(_variables, _destinations, protector);

        _controller = new EnvironmentVariablesController(
            service,
            _variables,
            NullLogger<EnvironmentVariablesController>.Instance,
            new DefaultTenantProvider());

        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext()
        };
    }

    [Fact]
    public async Task List_ReturnsOkWithVariables()
    {
        var createResult = await _controller.CreateOrUpdate(new CreateEnvironmentVariableRequest
        {
            Name = "TEST_API_KEY",
            Value = "super-secret-123",
            Description = "Test key"
        }, CancellationToken.None);

        var listResult = await _controller.List(CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(listResult);
        var items = Assert.IsAssignableFrom<IEnumerable<EnvironmentVariableDto>>(ok.Value);

        var item = Assert.Single(items);
        Assert.Equal("TEST_API_KEY", item.Name);
        Assert.Equal("Test key", item.Description);
    }

    [Fact]
    public async Task CreateOrUpdate_ValidInput_Returns201Created()
    {
        var result = await _controller.CreateOrUpdate(new CreateEnvironmentVariableRequest
        {
            Name = "DB_SECRET",
            Value = "password123!",
            Description = "Database password"
        }, CancellationToken.None);

        var statusResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status201Created, statusResult.StatusCode);

        var dto = Assert.IsType<EnvironmentVariableDto>(statusResult.Value);
        Assert.Equal("DB_SECRET", dto.Name);
        Assert.Equal("Database password", dto.Description);
    }

    [Fact]
    public async Task CreateOrUpdate_InvalidName_Returns400BadRequest()
    {
        var result = await _controller.CreateOrUpdate(new CreateEnvironmentVariableRequest
        {
            Name = "invalid name with spaces",
            Value = "value",
            Description = "desc"
        }, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Update_ExistingVariable_Returns200Ok()
    {
        var createResult = await _controller.CreateOrUpdate(new CreateEnvironmentVariableRequest
        {
            Name = "WEBHOOK_SECRET",
            Value = "old_secret",
            Description = "Old desc"
        }, CancellationToken.None);

        var created = Assert.IsType<EnvironmentVariableDto>(((ObjectResult)createResult).Value);

        var updateResult = await _controller.Update(created.Id, new UpdateEnvironmentVariableRequest
        {
            Description = "Updated desc"
        }, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(updateResult);
        var updated = Assert.IsType<EnvironmentVariableDto>(ok.Value);
        Assert.Equal("Updated desc", updated.Description);
    }

    [Fact]
    public async Task Delete_NotReferenced_Returns204NoContent()
    {
        var createResult = await _controller.CreateOrUpdate(new CreateEnvironmentVariableRequest
        {
            Name = "UNUSED_SECRET",
            Value = "some_val",
            Description = "Unused"
        }, CancellationToken.None);

        var created = Assert.IsType<EnvironmentVariableDto>(((ObjectResult)createResult).Value);

        var deleteResult = await _controller.Delete(created.Id, CancellationToken.None);
        Assert.IsType<NoContentResult>(deleteResult);
    }

    [Fact]
    public async Task Delete_ReferencedByDestination_Returns409Conflict()
    {
        var createResult = await _controller.CreateOrUpdate(new CreateEnvironmentVariableRequest
        {
            Name = "PROD_REST_KEY",
            Value = "token-xyz",
            Description = "Prod key"
        }, CancellationToken.None);

        var created = Assert.IsType<EnvironmentVariableDto>(((ObjectResult)createResult).Value);

        // Add destination that references PROD_REST_KEY
        await _destinations.CreateAsync(new IntegrationDestination
        {
            TenantId = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            Name = "Main Webhook",
            CredentialPath = "env:PROD_REST_KEY",
            ConfigurationJson = "{\"url\": \"https://example.com/api\"}"
        });

        var deleteResult = await _controller.Delete(created.Id, CancellationToken.None);
        var conflict = Assert.IsType<ConflictObjectResult>(deleteResult);
        Assert.NotNull(conflict.Value);
    }

    [Fact]
    public async Task Delete_NotFound_Returns404NotFound()
    {
        var deleteResult = await _controller.Delete(Guid.NewGuid(), CancellationToken.None);
        Assert.IsType<NotFoundObjectResult>(deleteResult);
    }
}
