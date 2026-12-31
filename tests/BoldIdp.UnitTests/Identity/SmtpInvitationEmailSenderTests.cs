using System.Net;
using System.Net.Sockets;
using System.Text;
using BoldIdp.Application.Identity;
using BoldIdp.Infrastructure.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using static BoldIdp.UnitTests.Identity.IdentityTestSupport;

namespace BoldIdp.UnitTests.Identity;

public sealed class SmtpInvitationEmailSenderTests
{
    /// <summary>A minimal SMTP server on localhost that records what it receives. No TLS.</summary>
    private sealed class FakeSmtpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _loop;

        public FakeSmtpServer(bool rejectAuth = false)
        {
            _listener.Start();
            _loop = Task.Run(() => AcceptAsync(rejectAuth));
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public List<string> RcptTo { get; } = new();
        public string? MailFrom { get; private set; }
        public string Data { get; private set; } = string.Empty;
        public string? AuthLine { get; private set; }

        private async Task AcceptAsync(bool rejectAuth)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync();
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
                await writer.WriteLineAsync("220 fake ESMTP");
                while (await reader.ReadLineAsync() is { } line)
                {
                    var upper = line.ToUpperInvariant();
                    if (upper.StartsWith("EHLO")) { await writer.WriteLineAsync("250-fake"); await writer.WriteLineAsync("250 AUTH LOGIN PLAIN"); }
                    else if (upper.StartsWith("AUTH"))
                    {
                        AuthLine = line;
                        if (rejectAuth) { await writer.WriteLineAsync("535 Authentication failed"); continue; }
                        if (upper.StartsWith("AUTH LOGIN") && line.Trim().Split(' ').Length == 2)
                        {
                            await writer.WriteLineAsync("334 VXNlcm5hbWU6"); await reader.ReadLineAsync();
                            await writer.WriteLineAsync("334 UGFzc3dvcmQ6"); await reader.ReadLineAsync();
                        }
                        else if (upper.StartsWith("AUTH LOGIN"))
                        {
                            await writer.WriteLineAsync("334 UGFzc3dvcmQ6"); await reader.ReadLineAsync();
                        }
                        await writer.WriteLineAsync("235 OK");
                    }
                    else if (upper.StartsWith("MAIL FROM")) { MailFrom = line; await writer.WriteLineAsync(rejectAuth ? "530 Authentication required" : "250 OK"); }
                    else if (upper.StartsWith("RCPT TO")) { RcptTo.Add(line); await writer.WriteLineAsync("250 OK"); }
                    else if (upper == "DATA")
                    {
                        await writer.WriteLineAsync("354 End with .");
                        var data = new StringBuilder();
                        while (await reader.ReadLineAsync() is { } d && d != ".") data.AppendLine(d);
                        Data = data.ToString();
                        await writer.WriteLineAsync("250 Queued");
                    }
                    else if (upper == "QUIT") { await writer.WriteLineAsync("221 Bye"); break; }
                    else await writer.WriteLineAsync("250 OK");
                }
            }
            catch (Exception)
            {
                // Test server: connection errors end the session.
            }
        }

        public Task Done => _loop;

        public void Dispose() => _listener.Stop();
    }

    private static SmtpInvitationEmailSender Sender(EmailSettings settings, InMemoryInvitationOutbox? outbox = null, Microsoft.Extensions.Logging.ILogger<SmtpInvitationEmailSender>? logger = null) =>
        new(outbox ?? new InMemoryInvitationOutbox(), new StaticOptions(settings), logger ?? NullLogger<SmtpInvitationEmailSender>.Instance);

    private sealed class CapturingLogger : Microsoft.Extensions.Logging.ILogger<SmtpInvitationEmailSender>
    {
        public List<string> Messages { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }

    private sealed class StaticOptions(EmailSettings value) : IOptionsMonitor<EmailSettings>
    {
        public EmailSettings CurrentValue => value;
        public EmailSettings Get(string? name) => value;
        public IDisposable? OnChange(Action<EmailSettings, string?> listener) => null;
    }

    private static InvitationEmail Email() =>
        InvitationEmailComposer.Compose("marco@contoso.example", "Marco Ortiz", "Asha Verma", "https://idp.example/accept-invitation?token=abc", Now.AddDays(14));

    [Fact]
    public async Task Not_Configured_Logs_Only_And_Keeps_The_Outbox()
    {
        var outbox = new InMemoryInvitationOutbox();
        var result = await Sender(new EmailSettings(), outbox).SendAsync(Email());
        Assert.Equal(InvitationDelivery.NotConfigured, result);
        Assert.NotNull(outbox.LatestFor("marco@contoso.example"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task The_Link_Is_Logged_Only_In_Development(bool development, bool serverConfigured)
    {
        var log = new CapturingLogger();
        // Port 1 refuses the connection, so a configured server fails.
        var settings = serverConfigured ? new EmailSettings { Host = "127.0.0.1", Port = 1, Username = "noreply@bold-idp.example" } : new EmailSettings();
        var result = await new SmtpInvitationEmailSender(new InMemoryInvitationOutbox(), new StaticOptions(settings), log, logLinks: development).SendAsync(Email());

        Assert.Equal(serverConfigured ? InvitationDelivery.Failed : InvitationDelivery.NotConfigured, result);
        var message = Assert.Single(log.Messages);
        Assert.Contains("marco@contoso.example", message);
        Assert.Equal(development, message.Contains("token=abc"));
        Assert.Equal(!development, message.Contains("Admin > Users"));
    }

    [Fact]
    public void Configured_Needs_Host_And_An_Email_Address_As_Username()
    {
        Assert.False(new EmailSettings { Host = "smtp.example" }.IsConfigured);
        Assert.False(new EmailSettings { Username = "noreply@example" }.IsConfigured);
        Assert.False(new EmailSettings { Host = "smtp.example", Username = "apikey" }.IsConfigured);
        Assert.True(new EmailSettings { Host = "smtp.example", Username = "noreply@example" }.IsConfigured);
    }

    [Fact]
    public void Configuration_Cannot_Turn_Tls_Off()
    {
        var settings = new EmailSettings();
        Microsoft.Extensions.Configuration.ConfigurationBinder.Bind(
            Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(
                new Microsoft.Extensions.Configuration.ConfigurationBuilder(), new Dictionary<string, string?> { ["EnableSsl"] = "false", ["Host"] = "smtp.example" }).Build(), settings);

        Assert.Equal("smtp.example", settings.Host);
        Assert.True(settings.EnableSsl);
    }

    [Fact]
    public async Task Sends_To_The_Smtp_Server_With_Text_And_Html()
    {
        using var server = new FakeSmtpServer();
        var outbox = new InMemoryInvitationOutbox();
        var result = await Sender(new EmailSettings { Host = "127.0.0.1", Port = server.Port, EnableSsl = false, Username = "noreply@bold-idp.example" }, outbox)
            .SendAsync(Email());
        await server.Done.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(InvitationDelivery.Sent, result);
        Assert.Contains("noreply@bold-idp.example", server.MailFrom);
        Assert.Contains("marco@contoso.example", Assert.Single(server.RcptTo));
        Assert.Contains("Bold IDP", server.Data);
        Assert.Contains("Subject: You're invited to Bold IDP", server.Data);
        Assert.Contains("text/plain", server.Data);
        Assert.Contains("text/html", server.Data);
        Assert.Null(server.AuthLine);
        Assert.NotNull(outbox.LatestFor("marco@contoso.example"));
    }

    [Fact]
    public async Task Logs_In_When_A_Password_Is_Set()
    {
        using var server = new FakeSmtpServer();
        var result = await Sender(new EmailSettings { Host = "127.0.0.1", Port = server.Port, EnableSsl = false, Username = "noreply@bold-idp.example", Password = "secret" })
            .SendAsync(Email());
        await server.Done.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(InvitationDelivery.Sent, result);
        Assert.NotNull(server.AuthLine);
    }

    [Fact]
    public async Task Rejected_Login_Is_Reported_As_Failed_Not_Thrown()
    {
        using var server = new FakeSmtpServer(rejectAuth: true);
        var result = await Sender(new EmailSettings { Host = "127.0.0.1", Port = server.Port, EnableSsl = false, Username = "noreply@bold-idp.example", Password = "wrong" })
            .SendAsync(Email());
        Assert.Equal(InvitationDelivery.Failed, result);
    }

    [Fact]
    public async Task Rejected_Login_Logs_The_Reason_And_What_To_Check_Without_The_Password()
    {
        using var server = new FakeSmtpServer(rejectAuth: true);
        var logger = new CapturingLogger();
        await Sender(new EmailSettings { Host = "127.0.0.1", Port = server.Port, EnableSsl = false, Username = "noreply@bold-idp.example", Password = "wrong-secret" }, logger: logger)
            .SendAsync(Email());

        var warning = Assert.Single(logger.Messages, m => m.Contains("could not be sent"));
        Assert.Contains("Reason:", warning);
        Assert.Contains("Email:Username", warning);
        Assert.DoesNotContain("token=abc", warning);
        Assert.Contains("Admin > Users", warning);
        Assert.DoesNotContain("wrong-secret", warning);
    }

    [Fact]
    public async Task Connection_Closed_During_Sign_In_Points_To_The_App_Password()
    {
        // Gmail answers a wrong user name / app password by closing the connection instead of sending 535.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
            await writer.WriteLineAsync("220 fake");
            while (await reader.ReadLineAsync() is { } line)
            {
                if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase)) { await writer.WriteLineAsync("250-fake"); await writer.WriteLineAsync("250 AUTH LOGIN PLAIN"); }
                else if (line.StartsWith("AUTH", StringComparison.OrdinalIgnoreCase)) { break; }
                else { await writer.WriteLineAsync("250 ok"); }
            }
        });

        var logger = new CapturingLogger();
        var result = await Sender(new EmailSettings { Host = "127.0.0.1", Port = port, EnableSsl = false, Username = "me@gmail.example", Password = "wrong-secret", TimeoutSeconds = 5 }, logger: logger)
            .SendAsync(Email());
        await serverTask;
        listener.Stop();

        Assert.Equal(InvitationDelivery.Failed, result);
        var warning = Assert.Single(logger.Messages, m => m.Contains("could not be sent", StringComparison.Ordinal));
        Assert.Contains("closed the connection", warning, StringComparison.Ordinal);
        Assert.Contains("app password", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("wrong-secret", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unreachable_Server_Is_Reported_As_Failed_Not_Thrown()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var result = await Sender(new EmailSettings { Host = "127.0.0.1", Port = port, EnableSsl = false, Username = "noreply@bold-idp.example", TimeoutSeconds = 5 })
            .SendAsync(Email());
        Assert.Equal(InvitationDelivery.Failed, result);
    }

    [Fact]
    public void Html_Body_Has_The_Link_And_Escapes_Names()
    {
        var email = InvitationEmailComposer.Compose("x@example", "<script>", "Asha & Co", "https://idp.example/accept-invitation?token=a&b", Now.AddDays(14));
        Assert.Contains("&lt;script&gt;", email.HtmlBody);
        Assert.Contains("Asha &amp; Co", email.HtmlBody);
        Assert.Contains("https://idp.example/accept-invitation?token=a&amp;b", email.HtmlBody);
        Assert.Contains("Set your password", email.HtmlBody);
    }
}
