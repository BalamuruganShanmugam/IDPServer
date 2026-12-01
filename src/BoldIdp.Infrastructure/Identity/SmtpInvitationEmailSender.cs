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
            _logger.LogWarning(ex, "Email \"{Subject}\" to {Email} could not be sent via {Host}:{Port}. Reason: {Reason} Check: {Hint} Link: {AcceptUrl}",
                email.Subject, email.ToEmail, settings.Host, settings.Port, Reason(ex), Hint(ex, settings), email.AcceptUrl);
            return InvitationDelivery.Failed;
        }
    }

    /// <summary>The innermost message, which carries the SMTP server's own answer (e.g. "5.7.8 Username and Password not accepted").</summary>
    private static string Reason(Exception ex)
    {
        var inner = ex;
        while (inner.InnerException is not null)
        {
            inner = inner.InnerException;
        }

        var status = ex is SmtpException smtp ? $"SMTP {(int)smtp.StatusCode} {smtp.StatusCode}: " : string.Empty;
        return ReferenceEquals(inner, ex) ? status + ex.Message : $"{status}{ex.Message} {inner.Message}";
    }

    /// <summary>The setting most likely to be wrong for this kind of failure.</summary>
    private static string Hint(Exception ex, EmailSettings settings)
    {
        var text = Reason(ex);
        if (ex is SmtpException { StatusCode: SmtpStatusCode.ClientNotPermitted or SmtpStatusCode.MustIssueStartTlsFirst }
            || text.Contains("Authentication", StringComparison.OrdinalIgnoreCase) || text.Contains("5.7.", StringComparison.Ordinal) || text.Contains("535", StringComparison.Ordinal))
        {
            return "Email:Username and Email:Password. Gmail and Microsoft 365 need an app password (2-Step Verification on), not the normal account password.";
        }

        // Gmail answers a wrong user name or app password by closing the connection (no 535 reply).
        if (!string.IsNullOrWhiteSpace(settings.Username) && text.Contains("connection was closed", StringComparison.OrdinalIgnoreCase))
        {
            return "the mail server closed the connection while signing in, which is how Gmail rejects the sign-in. Set Email:Password to a Google app password "
                + "(Google Account > Security > 2-Step Verification on > App passwords, 16 letters, no spaces), make Email:Username the full Gmail address that created it, "
                + "and Email:FromAddress the same address. Your normal Gmail password does not work.";
        }

        if (ex is OperationCanceledException || text.Contains("timed out", StringComparison.OrdinalIgnoreCase))
        {
            return $"that {settings.Host}:{settings.Port} can be reached from this machine (firewall, VPN, proxy). Use port 587 with EnableSsl true; port 465 is not supported.";
        }

        if (text.Contains("SSL", StringComparison.OrdinalIgnoreCase) || text.Contains("TLS", StringComparison.OrdinalIgnoreCase) || ex is System.Security.Authentication.AuthenticationException)
        {
            return "Email:EnableSsl (true for Gmail / Microsoft 365 on port 587, false for smtp4dev).";
        }

        return string.IsNullOrWhiteSpace(settings.Username)
            ? "Email:Host, Email:Port and Email:EnableSsl. Email:Username is empty, so no sign-in is sent to the mail server."
            : "Email:Host, Email:Port, Email:EnableSsl, Email:Username and Email:Password.";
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
