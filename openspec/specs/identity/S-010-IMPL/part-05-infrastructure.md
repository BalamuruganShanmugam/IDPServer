# S-010-IMPL Server (bold-idp-server) — Part 5 of 8: Infrastructure

Read `README.md` in this folder first. Do the files below in order. Do not change any file that is not listed.

Part 5 creates the in-memory stores, password hashing, secure tokens and the email senders (SMTP when configured, otherwise the link is written to the log).

| # | File | Action | Lines |
|---|---|---|---|
| 1 | `src/BoldIdp.Infrastructure/Identity/InMemoryIdentityStores.cs` | CREATE | 71 |
| 2 | `src/BoldIdp.Infrastructure/Identity/InMemoryAdminAuditEventRepository.cs` | CREATE | 34 |
| 3 | `src/BoldIdp.Infrastructure/Identity/Pbkdf2PasswordHasher.cs` | CREATE | 52 |
| 4 | `src/BoldIdp.Infrastructure/Identity/SecureTokenService.cs` | CREATE | 18 |
| 5 | `src/BoldIdp.Infrastructure/Identity/EmailSettings.cs` | CREATE | 37 |
| 6 | `src/BoldIdp.Infrastructure/Identity/LoggingInvitationEmailSender.cs` | CREATE | 39 |
| 7 | `src/BoldIdp.Infrastructure/Identity/SmtpInvitationEmailSender.cs` | CREATE | 90 |
| 8 | `src/BoldIdp.Infrastructure/Identity/IdentityInfrastructureRegistration.cs` | CREATE | 21 |

---

### 1. CREATE `src/BoldIdp.Infrastructure/Identity/InMemoryIdentityStores.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **71 lines**.

~~~~csharp
using System.Collections.Concurrent;
using BoldIdp.Application.Identity;
using BoldIdp.Domain.Identity;

namespace BoldIdp.Infrastructure.Identity;

public sealed class InMemoryTenantUserRepository : ITenantUserRepository
{
    private readonly ConcurrentDictionary<Guid, TenantUser> _users = new();

    public Task SaveAsync(TenantUser user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        _users[user.Id] = user;
        return Task.CompletedTask;
    }

    public Task<TenantUser?> GetAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_users.TryGetValue(userId, out var u) && u.TenantId == tenantId && !u.IsDeleted ? u : null);

    public Task<TenantUser?> FindByEmailAsync(Guid tenantId, string normalizedEmail, CancellationToken cancellationToken = default) =>
        Task.FromResult(_users.Values.FirstOrDefault(u => u.TenantId == tenantId && !u.IsDeleted && string.Equals(u.NormalizedEmail, normalizedEmail, StringComparison.Ordinal)));

    public Task<TenantUser?> FindByInvitationTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        Task.FromResult(string.IsNullOrEmpty(tokenHash)
            ? null
            : _users.Values.FirstOrDefault(u => !u.IsDeleted && string.Equals(u.InvitationTokenHash, tokenHash, StringComparison.Ordinal)));

    public Task<TenantUser?> FindByPasswordResetTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        Task.FromResult(string.IsNullOrEmpty(tokenHash)
            ? null
            : _users.Values.FirstOrDefault(u => !u.IsDeleted && string.Equals(u.PasswordResetTokenHash, tokenHash, StringComparison.Ordinal)));

    public Task<IReadOnlyList<TenantUser>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TenantUser>>(_users.Values.Where(u => u.TenantId == tenantId && !u.IsDeleted).ToArray());
}

public sealed class InMemoryAuthSessionStore : IAuthSessionStore
{
    private readonly ConcurrentDictionary<Guid, AuthSession> _sessions = new();

    public Task SaveAsync(AuthSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        _sessions[session.Id] = session;
        return Task.CompletedTask;
    }

    public Task<AuthSession?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        Task.FromResult(_sessions.Values.FirstOrDefault(s => string.Equals(s.TokenHash, tokenHash, StringComparison.Ordinal)));

    public Task RevokeAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        if (_sessions.TryGetValue(sessionId, out var s))
        {
            _sessions[sessionId] = s with { Revoked = true };
        }

        return Task.CompletedTask;
    }

    public Task RevokeAllForUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        foreach (var s in _sessions.Values.Where(s => s.UserId == userId).ToArray())
        {
            _sessions[s.Id] = s with { Revoked = true };
        }

        return Task.CompletedTask;
    }
}
~~~~

---

### 2. CREATE `src/BoldIdp.Infrastructure/Identity/InMemoryAdminAuditEventRepository.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **34 lines**.

~~~~csharp
using System.Collections.Concurrent;
using BoldIdp.Application.Identity;

namespace BoldIdp.Infrastructure.Identity;

public sealed class InMemoryAdminAuditEventRepository : IAdminAuditEventRepository
{
    private const int MaxEntries = 10_000;
    private readonly ConcurrentQueue<(long Sequence, AdminAuditEvent Event)> _items = new();
    private long _sequence;

    public Task AddAsync(AdminAuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        _items.Enqueue((Interlocked.Increment(ref _sequence), auditEvent));
        while (_items.Count > MaxEntries && _items.TryDequeue(out _))
        {
        }

        return Task.CompletedTask;
    }

    public Task<(IReadOnlyList<AdminAuditEvent> Items, int Total)> ListAsync(Guid tenantId, string? category, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var matching = _items
            .Where(e => e.Event.TenantId == tenantId && (category is null || e.Event.Category == category))
            .OrderByDescending(e => e.Event.OccurredOn)
            .ThenByDescending(e => e.Sequence)
            .Select(e => e.Event)
            .ToArray();
        IReadOnlyList<AdminAuditEvent> items = matching.Skip((page - 1) * pageSize).Take(pageSize).ToArray();
        return Task.FromResult((items, matching.Length));
    }
}
~~~~

---

### 3. CREATE `src/BoldIdp.Infrastructure/Identity/Pbkdf2PasswordHasher.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **52 lines**.

~~~~csharp
using System.Security.Cryptography;
using System.Text;
using BoldIdp.Application.Identity;
using Microsoft.Extensions.Options;

namespace BoldIdp.Infrastructure.Identity;

/// <summary>D-28: PBKDF2-HMAC-SHA256, 16-byte salt, 32-byte key. Iterations from Identity:PasswordIterations (minimum 1,000).</summary>
public sealed class Pbkdf2PasswordHasher : IUserPasswordHasher
{
    private const string Prefix = "pbkdf2-sha256";
    private const int SaltSize = 16;
    private const int KeySize = 32;
    private readonly int _iterations;

    public Pbkdf2PasswordHasher(IOptions<IdentitySettings> settings) =>
        _iterations = Math.Max(1_000, settings.Value.PasswordIterations);

    public string Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, _iterations, HashAlgorithmName.SHA256, KeySize);
        return $"{Prefix}.{_iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(key)}";
    }

    public bool Verify(string password, string passwordHash)
    {
        if (password is null || string.IsNullOrWhiteSpace(passwordHash))
        {
            return false;
        }

        var parts = passwordHash.Split('.');
        if (parts.Length != 4 || parts[0] != Prefix || !int.TryParse(parts[1], out var iterations) || iterations < 1)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
~~~~

---

### 4. CREATE `src/BoldIdp.Infrastructure/Identity/SecureTokenService.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **18 lines**.

~~~~csharp
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using BoldIdp.Application.Identity;

namespace BoldIdp.Infrastructure.Identity;

public sealed class SecureTokenService : ISecureTokenService
{
    public SecureToken Create()
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        return new SecureToken(token, Hash(token));
    }

    public string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? string.Empty))).ToLowerInvariant();
}
~~~~

---

### 5. CREATE `src/BoldIdp.Infrastructure/Identity/EmailSettings.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **37 lines**.

~~~~csharp
namespace BoldIdp.Infrastructure.Identity;

/// <summary>
/// Configuration section "Email": the SMTP server used to send invitation emails.
/// Leave Host or FromAddress empty to disable sending (the invitation link is then only written to the log).
/// In Docker set them as environment variables, e.g. Email__Host, Email__Port, Email__Username, Email__Password.
/// </summary>
public sealed class EmailSettings
{
    public const string SectionName = "Email";

    /// <summary>SMTP server name, e.g. smtp.office365.com. Empty = email off.</summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>587 (STARTTLS) is the usual port. Port 465 (implicit TLS) is not supported; use 587.</summary>
    public int Port { get; set; } = 587;

    /// <summary>Use TLS (STARTTLS). Turn off only for a local test server such as smtp4dev.</summary>
    public bool EnableSsl { get; set; } = true;

    /// <summary>SMTP user name. Empty = no authentication (relay).</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>SMTP password or app password. Keep it out of appsettings.json in production (environment variable or secret).</summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>Sender address, e.g. noreply@yourcompany.com. Empty = email off.</summary>
    public string FromAddress { get; set; } = string.Empty;

    /// <summary>Sender display name.</summary>
    public string FromName { get; set; } = "Bold IDP";

    /// <summary>Give up on the mail server after this many seconds.</summary>
    public int TimeoutSeconds { get; set; } = 30;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(FromAddress);
}
~~~~

---

### 6. CREATE `src/BoldIdp.Infrastructure/Identity/LoggingInvitationEmailSender.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **39 lines**.

~~~~csharp
using System.Collections.Concurrent;
using BoldIdp.Application.Identity;
using Microsoft.Extensions.Logging;

namespace BoldIdp.Infrastructure.Identity;

/// <summary>D-19: keeps every invitation email sent in this process. Used by tests and for local development.</summary>
public sealed class InMemoryInvitationOutbox
{
    private readonly ConcurrentQueue<InvitationEmail> _sent = new();

    public void Add(InvitationEmail email) => _sent.Enqueue(email);

    public IReadOnlyList<InvitationEmail> All => _sent.ToArray();

    /// <summary>The most recent email to that address (case-insensitive), or null.</summary>
    public InvitationEmail? LatestFor(string email) =>
        _sent.ToArray().LastOrDefault(e => string.Equals(e.ToEmail, email?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>Logs the link and stores the email in the outbox; sends nothing. Used in tests. The app uses <see cref="SmtpInvitationEmailSender"/>.</summary>
public sealed class LoggingInvitationEmailSender : IInvitationEmailSender
{
    private readonly InMemoryInvitationOutbox _outbox;
    private readonly ILogger<LoggingInvitationEmailSender> _logger;

    public LoggingInvitationEmailSender(InMemoryInvitationOutbox outbox, ILogger<LoggingInvitationEmailSender> logger)
    {
        _outbox = outbox;
        _logger = logger;
    }

    public Task<InvitationDelivery> SendAsync(InvitationEmail email, CancellationToken cancellationToken = default)
    {
        _outbox.Add(email);
        _logger.LogInformation("Invitation email for {Email}. Accept link: {AcceptUrl}", email.ToEmail, email.AcceptUrl);
        return Task.FromResult(InvitationDelivery.NotConfigured);
    }
}
~~~~

---

### 7. CREATE `src/BoldIdp.Infrastructure/Identity/SmtpInvitationEmailSender.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **90 lines**.

~~~~csharp
using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using BoldIdp.Application.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Infrastructure.Identity;

/// <summary>
/// Sends invitation emails through the SMTP server in the "Email" settings. When no server is configured it only logs
/// the link (as before). Every email is also kept in the in-memory outbox (tests, local development).
/// Never throws for delivery problems: the result tells the administrator what happened.
/// </summary>
public sealed class SmtpInvitationEmailSender : IInvitationEmailSender
{
    private readonly InMemoryInvitationOutbox _outbox;
    private readonly IOptionsMonitor<EmailSettings> _settings;
    private readonly ILogger<SmtpInvitationEmailSender> _logger;

    public SmtpInvitationEmailSender(InMemoryInvitationOutbox outbox, IOptionsMonitor<EmailSettings> settings, ILogger<SmtpInvitationEmailSender> logger)
    {
        _outbox = outbox;
        _settings = settings;
        _logger = logger;
    }

    public async Task<InvitationDelivery> SendAsync(InvitationEmail email, CancellationToken cancellationToken = default)
    {
        _outbox.Add(email);
        var settings = _settings.CurrentValue;

        if (!settings.IsConfigured)
        {
            _logger.LogInformation("Email is not configured. \"{Subject}\" for {Email}. Link: {AcceptUrl}", email.Subject, email.ToEmail, email.AcceptUrl);
            return InvitationDelivery.NotConfigured;
        }

        try
        {
            using var message = BuildMessage(email, settings);
            using var client = new SmtpClient(settings.Host.Trim(), settings.Port)
            {
                EnableSsl = settings.EnableSsl,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                Timeout = Math.Max(1, settings.TimeoutSeconds) * 1000,
            };
            if (!string.IsNullOrWhiteSpace(settings.Username))
            {
                client.UseDefaultCredentials = false;
                client.Credentials = new NetworkCredential(settings.Username, settings.Password);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, settings.TimeoutSeconds)));
            await client.SendMailAsync(message, timeout.Token);
            _logger.LogInformation("Email \"{Subject}\" sent to {Email}.", email.Subject, email.ToEmail);
            return InvitationDelivery.Sent;
        }
        catch (Exception ex) when (ex is SmtpException or InvalidOperationException or IOException or OperationCanceledException or FormatException or System.Security.Authentication.AuthenticationException)
        {
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            // The password is never logged. The link is, so an administrator can still reach the user.
            _logger.LogWarning(ex, "Email \"{Subject}\" to {Email} could not be sent via {Host}:{Port}. Link: {AcceptUrl}", email.Subject, email.ToEmail, settings.Host, settings.Port, email.AcceptUrl);
            return InvitationDelivery.Failed;
        }
    }

    private static MailMessage BuildMessage(InvitationEmail email, EmailSettings settings)
    {
        var message = new MailMessage
        {
            From = new MailAddress(settings.FromAddress.Trim(), settings.FromName),
            Subject = email.Subject,
            Body = email.Body,
            IsBodyHtml = false,
        };
        message.To.Add(new MailAddress(email.ToEmail, email.ToName));
        if (!string.IsNullOrEmpty(email.HtmlBody))
        {
            message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(email.HtmlBody, null, MediaTypeNames.Text.Html));
        }

        return message;
    }
}
~~~~

---

### 8. CREATE `src/BoldIdp.Infrastructure/Identity/IdentityInfrastructureRegistration.cs`

New file. Write the content below exactly, every line, nothing changed. Expected length: **21 lines**.

~~~~csharp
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
        services.AddSingleton<IUserPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<ISecureTokenService, SecureTokenService>();
        services.AddSingleton<InMemoryInvitationOutbox>();
        services.AddOptions<EmailSettings>().BindConfiguration(EmailSettings.SectionName);
        services.AddSingleton<IInvitationEmailSender, SmtpInvitationEmailSender>();
        services.AddSingleton<IAdminAuditEventRepository, InMemoryAdminAuditEventRepository>();
        return services;
    }
}
~~~~

---

When every file above is done, continue with Part 6.
