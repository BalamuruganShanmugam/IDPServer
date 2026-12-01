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
