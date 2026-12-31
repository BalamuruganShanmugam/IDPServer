using System.Net.Mail;

namespace BoldIdp.Infrastructure.Identity;

/// <summary>
/// Configuration section "Email": the SMTP server used to send invitation emails.
/// Emails are sent from Username. Leave Host or Username empty to disable sending (an administrator then copies the link in Admin > Users).
/// In Docker set them as environment variables, e.g. Email__Host, Email__Port, Email__Username, Email__Password.
/// </summary>
public sealed class EmailSettings
{
    public const string SectionName = "Email";

    /// <summary>SMTP server name, e.g. smtp.office365.com. Empty = email off.</summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>587 (STARTTLS) is the usual port. Port 465 (implicit TLS) is not supported; use 587.</summary>
    public int Port { get; set; } = 587;

    /// <summary>Always on (STARTTLS). Not a setting: internal, so configuration cannot change it. Only the tests turn it off, for their local server.</summary>
    internal bool EnableSsl { get; init; } = true;

    /// <summary>Email address that signs in to the mail server; emails are also sent from it, e.g. noreply@yourcompany.com. Empty = email off.</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>SMTP password or app password. Empty = no sign-in (an internal relay). Keep it out of appsettings.json in production (environment variable or secret).</summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>Give up on the mail server after this many seconds.</summary>
    public int TimeoutSeconds { get; set; } = 30;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && Sender is not null;

    /// <summary>The sender, or null when Username is not an email address.</summary>
    internal MailAddress? Sender =>
        MailAddress.TryCreate(Username?.Trim(), "Bold IDP", out var address) && address.Address == Username!.Trim() ? address : null;
}
