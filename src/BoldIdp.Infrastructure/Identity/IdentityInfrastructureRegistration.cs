using BoldIdp.Application.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace BoldIdp.Infrastructure.Identity;

/// <summary>In-memory identity stores (users, sessions, admin audit), password hashing, tokens and the invitation sender.</summary>
public static class IdentityInfrastructureRegistration
{
    public static IServiceCollection AddIdentityInfrastructure(this IServiceCollection services)
    {
        services.AddSingleton<ITenantUserRepository, InMemoryTenantUserRepository>();
        services.AddSingleton<IAuthSessionStore, InMemoryAuthSessionStore>();
        services.AddSingleton<IUserPasswordHasher>(_ => new Pbkdf2PasswordHasher());
        services.AddSingleton<ISecureTokenService, SecureTokenService>();
        services.AddSingleton<InMemoryInvitationOutbox>();
        services.AddOptions<EmailSettings>().BindConfiguration(EmailSettings.SectionName);
        services.AddSingleton<IInvitationEmailSender, SmtpInvitationEmailSender>();
        services.AddSingleton<IAdminAuditEventRepository, InMemoryAdminAuditEventRepository>();
        return services;
    }
}
