using BoldIdp.Application.Abstractions;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Integrations;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class SecretResolverTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly AesGcmSecretProtector Protector = new(new byte[32]);

    private sealed class Repo(EnvironmentVariable? stored) : IEnvironmentVariableRepository
    {
        public Task<EnvironmentVariable?> GetByNameAsync(string name, Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(name == "ERP_TOKEN" && tenantId == Tenant ? stored : null);
        public Task<EnvironmentVariable?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IEnumerable<EnvironmentVariable>> GetAllByTenantAsync(Guid tenantId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EnvironmentVariable> CreateAsync(EnvironmentVariable variable, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EnvironmentVariable> UpdateAsync(EnvironmentVariable variable, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, Guid tenantId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> NameExistsAsync(string name, Guid tenantId, Guid? excludeId = null, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static SecretResolver Create(EnvironmentVariable? stored) => new(new Repo(stored), Protector);

    [Fact]
    public async Task Env_reference_returns_the_decrypted_value()
    {
        var resolver = Create(new EnvironmentVariable { Name = "ERP_TOKEN", TenantId = Tenant, EncryptedValue = Protector.Protect("s3cret") });
        Assert.Equal("s3cret", await resolver.ResolveSecretAsync(Tenant, "env:ERP_TOKEN"));
    }

    [Fact]
    public async Task A_destination_uses_the_variables_of_the_organisation()
    {
        var variables = new BoldIdp.Infrastructure.Repositories.InMemoryEnvironmentVariableRepository();
        await variables.CreateAsync(new EnvironmentVariable { Name = "ERP_TOKEN", TenantId = BoldIdp.Application.DefaultTenant.Id, EncryptedValue = Protector.Protect("s3cret") });

        Assert.Equal("s3cret", await new SecretResolver(variables, Protector).ResolveSecretAsync(BoldIdp.Application.DefaultTenant.IntegrationsId, "env:ERP_TOKEN"));
    }

    [Fact]
    public async Task Missing_variable_throws_with_its_name()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Create(null).ResolveSecretAsync(Tenant, "env:ERP_TOKEN"));
        Assert.Contains("ERP_TOKEN", ex.Message);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("  ", "")]
    [InlineData("plain-value", "plain-value")]
    public async Task Non_env_references_pass_through(string input, string expected) =>
        Assert.Equal(expected, await Create(null).ResolveSecretAsync(Tenant, input));
}
