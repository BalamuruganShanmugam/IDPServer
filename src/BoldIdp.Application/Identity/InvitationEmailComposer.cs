using System.Globalization;
using System.Net;

namespace BoldIdp.Application.Identity;

public static class InvitationEmailComposer
{
    public const string Subject = "You're invited to Bold IDP";

    public static string AcceptUrl(string baseUrl, string token) =>
        $"{baseUrl}/accept-invitation?token={Uri.EscapeDataString(token)}";

    private static string Html(string toName, string invitedByName, string acceptUrl, DateTimeOffset expiresOn)
    {
        string E(string value) => WebUtility.HtmlEncode(value);
        var expires = expiresOn.ToUniversalTime().ToString("dd-MMM-yyyy HH:mm", CultureInfo.InvariantCulture);
        return $$"""
            <!DOCTYPE html>
            <html><body style="margin:0;padding:24px;background:#f4f6fa;font-family:Segoe UI,Arial,sans-serif;color:#1f2937">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr><td align="center">
            <table role="presentation" width="520" cellpadding="0" cellspacing="0" style="background:#ffffff;border-radius:12px;padding:32px">
            <tr><td style="font-size:20px;font-weight:600;padding-bottom:16px">Bold IDP</td></tr>
            <tr><td style="font-size:15px;line-height:1.6">
            <p>Hello {{E(toName)}},</p>
            <p>{{E(invitedByName)}} invited you to Bold IDP.</p>
            <p style="padding:12px 0"><a href="{{E(acceptUrl)}}" style="background:#0b63f6;color:#ffffff;text-decoration:none;padding:12px 20px;border-radius:8px;display:inline-block">Set your password</a></p>
            <p style="font-size:13px;color:#6b7280">This link expires on {{expires}} UTC. If the button does not work, copy this link into your browser:<br><a href="{{E(acceptUrl)}}" style="color:#0b63f6;word-break:break-all">{{E(acceptUrl)}}</a></p>
            <p style="font-size:13px;color:#6b7280">If you did not expect this invitation, you can ignore this email.</p>
            </td></tr></table></td></tr></table>
            </body></html>
            """;
    }

    public const string PasswordResetSubject = "Reset your Bold IDP password";

    public static string PasswordResetUrl(string baseUrl, string token) =>
        $"{baseUrl}/reset-password?token={Uri.EscapeDataString(token)}";

    /// <summary>The password reset email. Same delivery path as invitations.</summary>
    public static InvitationEmail ComposePasswordReset(string toEmail, string toName, string resetUrl, DateTimeOffset expiresOn, string? requestedByAdmin)
    {
        var expires = expiresOn.ToUniversalTime().ToString("dd-MMM-yyyy HH:mm", CultureInfo.InvariantCulture);
        var reason = requestedByAdmin is null
            ? "We received a request to reset your Bold IDP password."
            : $"{requestedByAdmin} started a password reset for your Bold IDP account.";
        var body = string.Join("\n",
            $"Hello {toName},",
            string.Empty,
            reason,
            string.Empty,
            $"Set a new password here: {resetUrl}",
            string.Empty,
            $"This link expires on {expires} UTC and works once.",
            "If you did not ask for this, ignore this email; your password stays the same.");

        string E(string value) => WebUtility.HtmlEncode(value);
        var html = $$"""
            <!DOCTYPE html>
            <html><body style="margin:0;padding:24px;background:#f4f6fa;font-family:Segoe UI,Arial,sans-serif;color:#1f2937">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr><td align="center">
            <table role="presentation" width="520" cellpadding="0" cellspacing="0" style="background:#ffffff;border-radius:12px;padding:32px">
            <tr><td style="font-size:20px;font-weight:600;padding-bottom:16px">Bold IDP</td></tr>
            <tr><td style="font-size:15px;line-height:1.6">
            <p>Hello {{E(toName)}},</p>
            <p>{{E(reason)}}</p>
            <p style="padding:12px 0"><a href="{{E(resetUrl)}}" style="background:#0b63f6;color:#ffffff;text-decoration:none;padding:12px 20px;border-radius:8px;display:inline-block">Set a new password</a></p>
            <p style="font-size:13px;color:#6b7280">This link expires on {{expires}} UTC and works once. If the button does not work, copy this link into your browser:<br><a href="{{E(resetUrl)}}" style="color:#0b63f6;word-break:break-all">{{E(resetUrl)}}</a></p>
            <p style="font-size:13px;color:#6b7280">If you did not ask for this, ignore this email; your password stays the same.</p>
            </td></tr></table></td></tr></table>
            </body></html>
            """;
        return new InvitationEmail(toEmail, toName, PasswordResetSubject, body, resetUrl, expiresOn) { HtmlBody = html };
    }

    public static InvitationEmail Compose(string toEmail, string toName, string invitedByName, string acceptUrl, DateTimeOffset expiresOn)
    {
        var body = string.Join("\n",
            $"Hello {toName},",
            string.Empty,
            $"{invitedByName} invited you to Bold IDP.",
            string.Empty,
            $"Set your password here: {acceptUrl}",
            string.Empty,
            $"This link expires on {expiresOn.ToUniversalTime().ToString("dd-MMM-yyyy HH:mm", CultureInfo.InvariantCulture)} UTC.");
        return new InvitationEmail(toEmail, toName, Subject, body, acceptUrl, expiresOn)
        {
            HtmlBody = Html(toName, invitedByName, acceptUrl, expiresOn),
        };
    }
}
