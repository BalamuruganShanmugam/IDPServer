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
