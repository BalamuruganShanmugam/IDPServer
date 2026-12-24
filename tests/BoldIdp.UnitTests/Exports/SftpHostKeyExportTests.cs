using BoldIdp.Application.Abstractions;
using BoldIdp.Application.Exports;
using BoldIdp.Application.Integrations;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Integrations;
using BoldIdp.Infrastructure.Repositories;
using BoldIdp.Infrastructure.Repositories.InMemory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests.Exports;

/// <summary>Work item 0001: SFTP destinations check the server's host key; one without a saved key records it at the first connection.</summary>
public sealed class SftpHostKeyExportTests
{
    private const string KeyA = "SHA256:AAAA";
    private const string KeyB = "SHA256:BBBB";
    private static readonly Guid Tenant = new("00000000-0000-0000-0000-000000000001");

    /// <summary>A server with one host key, deciding about it the way the real dispatcher does.</summary>
    private sealed class Server : ISftpDestinationDispatcher
    {
        public string Key = KeyA;
        public bool SignsIn = true;
        public int Uploads;

        private SftpResult Connect(SftpTarget target, bool upload)
        {
            if (SftpHostKeys.Problem(target, Key) is { } problem) return new SftpResult(false, problem.Message, [], Key, problem.Status);
            if (!SignsIn) return new SftpResult(false, "The SFTP server rejected the credentials.", []);
            if (upload) Uploads++;
            return new SftpResult(true, "ok", [], Key);
        }

        public Task<SftpResult> TestAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default) => Task.FromResult(Connect(target, false));
        public Task<SftpResult> EnsureFolderAsync(Guid tenantId, SftpTarget target, CancellationToken cancellationToken = default) => Task.FromResult(Connect(target, false));
        public Task<SftpResult> SendAsync(Guid tenantId, SftpDeliveryRequest request, CancellationToken cancellationToken = default) => Task.FromResult(Connect(request.Target, true));
    }

    private sealed class Env
    {
        public readonly Server Server = new();
        public readonly InMemoryIntegrationDestinationRepository Destinations = new();
        public readonly InMemoryExportJobRepository Jobs = new();
        public readonly InMemoryDeliveryAttemptRepository Attempts = new();
        public IntegrationDestination Destination = null!;
        private ExportExecutor _executor = null!;

        public static async Task<Env> CreateAsync(string extra = "")
        {
            var e = new Env();
            e.Destination = await e.Destinations.CreateAsync(new IntegrationDestination
            {
                TenantId = Tenant,
                Name = "s",
                DestinationType = IntegrationDestinationType.SFTP,
                ConfigurationJson = """{"host":"sftp.example.com","port":"22","username":"u","secret":"p","destDir":"/in","fieldMappings":"{}" """ + extra + "}",
            });
            e._executor = new ExportExecutor(e.Jobs, new InMemoryDeliveryRecordRepository(), e.Attempts, new InMemoryExportEventRepository(), new InMemoryExportExecutionLock(),
                null!, null!, null!, NullLogger<ExportExecutor>.Instance, null, e.Destinations, new DestinationOperationsService(null!, null!, e.Server));
            return e;
        }

        public async Task<ExportJob> DeliverAsync()
        {
            var job = ExportJob.CreatePending(Guid.NewGuid(), "Invoice", "m", "1", Destination.Id.ToString(), "c", "{}", "h", "t", DateTimeOffset.UtcNow);
            job.Queue(DateTimeOffset.UtcNow);
            await Jobs.SaveAsync(job);
            await _executor.ExecuteAsync(job.Id);
            return (await Jobs.GetAsync(job.Id))!;
        }

        public async Task<Dictionary<string, string>> ConfigAsync() => DestinationOperationsService.ParseConfig((await Destinations.GetByIdAsync(Destination.Id, Tenant))!.ConfigurationJson);
    }

    [Fact]
    public async Task The_first_delivery_records_the_key_and_the_next_one_expects_it()
    {
        var e = await Env.CreateAsync();
        var version = e.Destination.Version;

        Assert.Equal(ExportStatus.Exported, (await e.DeliverAsync()).Status);
        var config = await e.ConfigAsync();
        Assert.Equal((KeyA, "true"), (config["hostKeyFingerprint"], config["hostKeyRecordedAutomatically"]));
        // An edit that is open at that moment can still be saved.
        Assert.Equal(version, (await e.Destinations.GetByIdAsync(e.Destination.Id, Tenant))!.Version);

        // Checked from then on, although nobody confirmed it.
        e.Server.Key = KeyB;
        var refused = await e.DeliverAsync();
        Assert.NotEqual(ExportStatus.Exported, refused.Status);
        Assert.Equal(1, e.Server.Uploads);
        var attempt = (await e.Attempts.GetByExportJobAsync(refused.Id)).Last();
        Assert.Contains($"host key is now {KeyB} and the saved one is {KeyA}", attempt.FailureReason);
        Assert.Equal(KeyA, (await e.ConfigAsync())["hostKeyFingerprint"]);
    }

    [Fact]
    public async Task A_server_that_refuses_the_sign_in_is_not_recorded()
    {
        var e = await Env.CreateAsync();
        e.Server.SignsIn = false;
        await e.DeliverAsync();
        Assert.False((await e.ConfigAsync()).ContainsKey("hostKeyFingerprint"));
    }

    [Fact]
    public async Task An_accepted_key_is_used_and_stays_as_it_is()
    {
        var e = await Env.CreateAsync($$""" ,"hostKeyFingerprint":"{{KeyA}}" """);
        Assert.Equal(ExportStatus.Exported, (await e.DeliverAsync()).Status);
        Assert.False((await e.ConfigAsync()).ContainsKey("hostKeyRecordedAutomatically"));
    }

    [Theory]
    [InlineData(null, false, SftpHostKeyStatus.Unknown)]
    [InlineData(null, true, null)]
    [InlineData(KeyA, false, null)]
    [InlineData(KeyA + "=", false, null)]
    [InlineData(KeyB, true, SftpHostKeyStatus.Changed)]
    [InlineData("SHA256:aaaa", false, SftpHostKeyStatus.Changed)]
    public void The_key_is_accepted_only_when_it_is_the_saved_one_or_a_first_connection(string? saved, bool first, SftpHostKeyStatus? expected)
    {
        var target = new SftpTarget("h", 22, "Password", "u", "s", "/in", HostKey: saved, RecordFirstHostKey: first);
        Assert.Equal(expected, SftpHostKeys.Problem(target, KeyA)?.Status);
    }

    [Theory]
    [InlineData("h", "22", KeyA)]
    [InlineData("H ", "22", KeyA)]
    [InlineData("other", "22", null)]
    [InlineData("h", "2222", null)]
    public void A_save_without_the_key_keeps_the_saved_one_only_at_the_same_server(string host, string port, string? expected)
    {
        var stored = $$"""{"host":"h","port":"22","hostKeyFingerprint":"{{KeyA}}","hostKeyRecordedAutomatically":"true"}""";
        var (config, sameServer) = SftpHostKeys.KeepSaved($$"""{"host":"{{host}}","port":"{{port}}"}""", stored);
        var c = DestinationOperationsService.ParseConfig(config);
        Assert.Equal(expected, c.GetValueOrDefault("hostKeyFingerprint"));
        Assert.Equal(expected is not null, c.ContainsKey("hostKeyRecordedAutomatically"));
        Assert.Equal(expected is not null, sameServer);
    }
}
