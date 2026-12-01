using BoldIdp.Domain.Identity;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.Identity;

/// <summary>Master spec §11: creates the configured bootstrap administrator at startup when missing. No audit event.</summary>
public sealed class IdentityBootstrapHostedService : IHostedService
{
    private readonly ITenantUserRepository _users;
    private readonly IUserPasswordHasher _hasher;
    private readonly ITenantProvider _tenant;
    private readonly TimeProvider _clock;
    private readonly IOptions<IdentitySettings> _settings;
    private readonly ILogger<IdentityBootstrapHostedService> _logger;

    public IdentityBootstrapHostedService(ITenantUserRepository users, IUserPasswordHasher hasher, ITenantProvider tenant, TimeProvider clock, IOptions<IdentitySettings> settings, ILogger<IdentityBootstrapHostedService> logger)
    {
        _users = users;
        _hasher = hasher;
        _tenant = tenant;
        _clock = clock;
        _settings = settings;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var admin = _settings.Value.BootstrapAdmin;
        if (!admin.IsConfigured)
        {
            return;
        }

        var tenantId = _tenant.GetTenantId();
        if (await _users.FindByEmailAsync(tenantId, UserRules.NormalizeEmail(admin.Email), cancellationToken) is not null)
        {
            return;
        }

        var user = TenantUser.CreateActive(tenantId, admin.Name, admin.Email,
            new[] { new RoleAssignment(UserRole.TenantAdmin, true, Array.Empty<string>()) },
            _hasher.Hash(admin.Password), _clock.GetUtcNow());
        await _users.SaveAsync(user, cancellationToken);
        _logger.LogInformation("Bootstrap administrator {UserId} created.", user.Id);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
