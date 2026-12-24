using BoldIdp.Application;
using BoldIdp.Application.Abstractions;
using BoldIdp.Application.SftpIntake;
using BoldIdp.Domain.SftpIntake;
using BoldIdp.Infrastructure.EmailIntake;
using BoldIdp.Infrastructure.SftpIntake;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BoldIdp.UnitTests.SftpIntake;

/// <summary>S-009F server rules (AC-SFTP-02 to AC-SFTP-08) against an in-memory SFTP server.</summary>
public sealed class SftpIntakeTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly byte[] Pdf = { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x37 };
    private const string Fingerprint = "SHA256:AbCdEfGhIjKlMnOpQrStUvWxYz0123456789abcdefg";

    private readonly ManualClock _clock = new();
    private readonly InMemorySftpSourceRepository _sources = new();
    private readonly InMemorySftpLedger _ledger = new();
    private readonly InMemoryEmailActivityRepository _activity = new();
    private readonly FakeServer _server = new();
    private readonly RecordingIngestor _ingestor = new();
    private readonly PlainProtector _protector = new();
    private readonly BoldIdp.Application.Integrations.SftpHostPolicy _hosts = new(new BoldIdp.Application.Integrations.SftpHostOptions(),
        (host, _) => Task.FromResult(new[] { System.Net.IPAddress.Parse(host.EndsWith(".corp.example", StringComparison.Ordinal) ? "10.1.2.3" : "93.184.216.34") }));

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class NoSecrets : ISecretResolver
    {
        public Task<string> ResolveSecretAsync(Guid tenantId, string secretReference, CancellationToken cancellationToken = default) =>
            Task.FromResult(secretReference);
    }

    private sealed class Tenancy : ITenantProvider
    {
        public Guid GetTenantId() => Tenant;
    }

    private sealed class PlainProtector : ISftpSecretProtector
    {
        public string Protect(string secret) => "enc:" + secret;

        public string Unprotect(string protectedSecret) => protectedSecret["enc:".Length..];
    }

    private sealed class RecordingIngestor : ISftpDocumentIngestor
    {
        public List<string> Imported { get; } = new();

        public Task<Guid> IngestAsync(Guid tenantId, string fileName, byte[] content, CancellationToken cancellationToken = default)
        {
            Imported.Add(fileName);
            return Task.FromResult(Guid.NewGuid());
        }
    }

    /// <summary>An SFTP server in memory: files by absolute path, folders as a set.</summary>
    private sealed class FakeServer : ISftpConnector
    {
        public Dictionary<string, (byte[] Content, DateTimeOffset Modified)> Files { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Folders { get; } = new(StringComparer.Ordinal) { "/", "/incoming" };

        public string PresentedFingerprint { get; set; } = Fingerprint;

        public string Password { get; set; } = "pw";

        public Task<ISftpSession> ConnectAsync(SftpConnectionRequest request, CancellationToken cancellationToken = default)
        {
            var key = new SftpHostKey("ssh-ed25519", PresentedFingerprint);
            if (request.ExpectedFingerprint is not null && request.ExpectedFingerprint != PresentedFingerprint)
                throw new SftpConnectorException(SftpErrorCode.HostKeyMismatch, "Server identity verification failed.", key);
            if (request.Password != Password)
                throw new SftpConnectorException(SftpErrorCode.AuthFailed, "Authentication failed. Check the user name and credentials.", key);
            return Task.FromResult<ISftpSession>(new Session(this, key));
        }

        public SftpKeyInfo InspectKey(string privateKey, string? passphrase) =>
            privateKey.Contains("PRIVATE KEY", StringComparison.Ordinal) ? new SftpKeyInfo("ssh-ed25519", "ssh-ed25519, 256 bits") : throw SftpSourceValidationException.For("privateKey", "Not a key.");

        public void Put(string path, byte[] content, DateTimeOffset modified)
        {
            Files[path] = (content, modified);
            for (var p = SftpPaths.Parent(path); ; p = SftpPaths.Parent(p))
            {
                Folders.Add(p);
                if (p == "/") break;
            }
        }

        private sealed class Session : ISftpSession
        {
            private readonly FakeServer _s;

            public Session(FakeServer server, SftpHostKey key)
            {
                _s = server;
                HostKey = key;
            }

            public SftpHostKey HostKey { get; }

            public bool DirectoryExists(string path) => _s.Folders.Contains(SftpIntakeRules.NormalizeRemotePath(path));

            public bool FileExists(string path) => _s.Files.ContainsKey(path);

            public IReadOnlyList<SftpRemoteFile> ListFiles(string root, bool recursive, int maxDepth, IReadOnlyCollection<string> excludedFolders) =>
                _s.Files
                    .Where(f => SftpPaths.IsSameOrBelow(SftpPaths.Parent(f.Key), root))
                    .Where(f => recursive || SftpPaths.Parent(f.Key) == SftpIntakeRules.NormalizeRemotePath(root))
                    .Where(f => !excludedFolders.Any(x => SftpPaths.IsSameOrBelow(f.Key, x)))
                    .Select(f => new SftpRemoteFile(f.Key, f.Key[(root.Length + 1)..], f.Key[(f.Key.LastIndexOf('/') + 1)..], f.Value.Content.Length, f.Value.Modified))
                    .ToArray();

            public byte[] Download(string path, long maxBytes) => _s.Files[path].Content;

            public void EnsureDirectory(string path) => _s.Folders.Add(SftpIntakeRules.NormalizeRemotePath(path));

            public void Rename(string fromPath, string toPath)
            {
                if (_s.Files.ContainsKey(toPath)) throw new SftpConnectorException(SftpErrorCode.PermissionDenied, "exists");
                _s.Files[toPath] = _s.Files[fromPath];
                _s.Files.Remove(fromPath);
            }

            public void Delete(string path) => _s.Files.Remove(path);

            public void WriteSmallFile(string path, byte[] content) => _s.Files[path] = (content, DateTimeOffset.UtcNow);

            public void Dispose()
            {
            }
        }
    }

    private Microsoft.Extensions.Options.IOptions<SftpIntakeOptions> Options() =>
        Microsoft.Extensions.Options.Options.Create(new SftpIntakeOptions { StabilitySeconds = 30, MaxFileSizeMb = 1 });

    private SftpIntakeProcessor Processor() =>
        new(_sources, _ledger, _activity, _server, _protector, new NoSecrets(), _ingestor, Options(), _clock, NullLogger<SftpIntakeProcessor>.Instance);

    private SftpSourceService Service() =>
        new(_sources, _ledger, _activity, _server, _protector, new NoSecrets(), new Tenancy(), Options(), _clock, NullLogger<SftpSourceService>.Instance, _hosts);

    private static SftpSourceRequest Request(string afterImport = "Move", string? fingerprint = Fingerprint, string? failed = "/failed") => new()
    {
        Name = "Vendor invoices",
        Host = "sftp.company.com",
        Port = 22,
        Username = "vendor",
        AuthMethod = "Password",
        Password = "pw",
        HostKeyFingerprint = fingerprint,
        SourceFolder = "/incoming",
        AfterImport = afterImport,
        ProcessedFolder = "/processed",
        FailedFolder = failed,
        PollIntervalMinutes = 5,
        Enabled = true
    };

    private async Task<SftpSource> CreateAsync(SftpSourceRequest request)
    {
        var dto = await Service().CreateAsync(request);
        return (await _sources.GetAsync(Tenant, dto.Id))!;
    }

    /// <summary>Work item 0001: a private server is refused on create and on update, so nothing is saved that the poller would refuse.</summary>
    [Fact]
    public async Task Saving_a_source_on_a_private_server_is_refused_with_a_host_error()
    {
        var request = Request() with { Host = "files.corp.example" };
        var create = await Assert.ThrowsAsync<SftpSourceValidationException>(() => Service().CreateAsync(request));
        Assert.Contains(create.Errors, e => e.Field == "host" && e.Message == BoldIdp.Application.Integrations.SftpHostPolicy.PrivateNetworkMessage);
        Assert.Empty(await _sources.ListAsync(Tenant));

        var saved = await CreateAsync(Request());
        await Assert.ThrowsAsync<SftpSourceValidationException>(() => Service().UpdateAsync(saved.Id, request));
        Assert.Equal("sftp.company.com", (await _sources.GetAsync(Tenant, saved.Id))!.Settings.Host);
    }

    private async Task PollAsync(Guid id, TimeSpan after)
    {
        _clock.Now += after;
        await Processor().RunAsync((await _sources.GetAsync(Tenant, id))!);
    }

    [Fact]
    public async Task Secrets_are_encrypted_and_never_in_the_dto()
    {
        var dto = await Service().CreateAsync(Request());
        Assert.True(dto.HasPassword);
        Assert.Equal("enc:pw", (await _sources.GetAsync(Tenant, dto.Id))!.Secrets.ProtectedPassword);
        Assert.DoesNotContain(typeof(SftpSourceDto).GetProperties(), p => p.Name is "Password" or "PrivateKey" or "PrivateKeyPassphrase");
    }

    [Fact]
    public async Task Update_without_password_keeps_the_saved_one()
    {
        var dto = await Service().CreateAsync(Request());
        await Service().UpdateAsync(dto.Id, Request() with { Password = null, Name = "Renamed source" });
        Assert.Equal("enc:pw", (await _sources.GetAsync(Tenant, dto.Id))!.Secrets.ProtectedPassword);
    }

    [Fact]
    public async Task Validation_collects_field_errors()
    {
        var ex = await Assert.ThrowsAsync<SftpSourceValidationException>(() => Service().CreateAsync(Request() with
        {
            Host = "sftp://x",
            Port = 70000,
            Password = null,
            ProcessedFolder = "/incoming",
            Name = "ab"
        }));
        var fields = ex.Errors.Select(e => e.Field).ToArray();
        Assert.Contains("host", fields);
        Assert.Contains("port", fields);
        Assert.Contains("password", fields);
        Assert.Contains("processedFolder", fields);
        Assert.Contains("name", fields);
    }

    [Fact]
    public async Task A_file_is_imported_only_after_it_stops_changing()
    {
        var source = await CreateAsync(Request());
        _server.Put("/incoming/INV-1.pdf", Pdf, _clock.Now);
        await PollAsync(source.Id, TimeSpan.Zero);
        Assert.Empty(_ingestor.Imported);

        _server.Put("/incoming/INV-1.pdf", Pdf.Concat(Pdf).ToArray(), _clock.Now.AddSeconds(20)); // still uploading
        await PollAsync(source.Id, TimeSpan.FromSeconds(31));
        Assert.Empty(_ingestor.Imported);

        await PollAsync(source.Id, TimeSpan.FromSeconds(31));
        Assert.Equal(new[] { "INV-1.pdf" }, _ingestor.Imported);
        Assert.True(_server.Files.ContainsKey("/processed/INV-1.pdf"));
    }

    [Fact]
    public async Task Leave_never_imports_twice_but_imports_a_replaced_file()
    {
        var source = await CreateAsync(Request(afterImport: "Leave"));
        _server.Put("/incoming/a.pdf", Pdf, _clock.Now);
        await PollAsync(source.Id, TimeSpan.Zero);
        await PollAsync(source.Id, TimeSpan.FromSeconds(31));
        await PollAsync(source.Id, TimeSpan.FromMinutes(6));
        Assert.Single(_ingestor.Imported);
        Assert.True(_server.Files.ContainsKey("/incoming/a.pdf"));

        _server.Put("/incoming/a.pdf", Pdf, _clock.Now.AddMinutes(1));
        await PollAsync(source.Id, TimeSpan.FromMinutes(6));
        await PollAsync(source.Id, TimeSpan.FromSeconds(31));
        Assert.Equal(2, _ingestor.Imported.Count);
    }

    [Fact]
    public async Task Move_keeps_subfolders_and_never_overwrites()
    {
        var source = await CreateAsync(Request() with { IncludeSubfolders = true });
        _server.Put("/processed/apac/inv.pdf", Pdf, _clock.Now);
        _server.Put("/incoming/apac/inv.pdf", Pdf, _clock.Now);
        await PollAsync(source.Id, TimeSpan.Zero);
        await PollAsync(source.Id, TimeSpan.FromSeconds(31));
        Assert.Contains(_server.Files.Keys, k => k.StartsWith("/processed/apac/inv_", StringComparison.Ordinal) && k.EndsWith("Z.pdf", StringComparison.Ordinal));
        Assert.True(_server.Files.ContainsKey("/processed/apac/inv.pdf"));
    }

    [Fact]
    public async Task Wrong_content_goes_to_the_failed_folder_and_is_not_ingested()
    {
        var source = await CreateAsync(Request());
        _server.Put("/incoming/fake.pdf", new byte[] { 1, 2, 3, 4, 5 }, _clock.Now);
        await PollAsync(source.Id, TimeSpan.Zero);
        await PollAsync(source.Id, TimeSpan.FromSeconds(31));
        Assert.Empty(_ingestor.Imported);
        Assert.True(_server.Files.ContainsKey("/failed/fake.pdf"));
    }

    [Fact]
    public async Task Unsupported_and_temporary_files_are_left_alone()
    {
        var source = await CreateAsync(Request());
        _server.Put("/incoming/notes.txt", Pdf, _clock.Now);
        _server.Put("/incoming/upload.pdf.part", Pdf, _clock.Now);
        await PollAsync(source.Id, TimeSpan.Zero);
        await PollAsync(source.Id, TimeSpan.FromSeconds(31));
        Assert.Empty(_ingestor.Imported);
        Assert.True(_server.Files.ContainsKey("/incoming/notes.txt"));
    }

    [Fact]
    public async Task Host_key_mismatch_stops_the_source_at_once()
    {
        var source = await CreateAsync(Request());
        _server.PresentedFingerprint = "SHA256:ZZZZEfGhIjKlMnOpQrStUvWxYz0123456789abcdefg";
        await PollAsync(source.Id, TimeSpan.Zero);
        var after = (await _sources.GetAsync(Tenant, source.Id))!;
        Assert.Equal(SftpSourceStatus.Error, after.Status);
        Assert.False(after.IsDue(_clock.Now.AddHours(1)));
    }

    [Fact]
    public async Task Repeated_failures_give_warning_then_error()
    {
        var source = await CreateAsync(Request());
        _server.Password = "changed";
        for (var i = 0; i < 3; i++) await PollAsync(source.Id, TimeSpan.FromMinutes(6));
        Assert.Equal(SftpSourceStatus.Warning, (await _sources.GetAsync(Tenant, source.Id))!.Status);
        for (var i = 0; i < 7; i++) await PollAsync(source.Id, TimeSpan.FromMinutes(6));
        Assert.Equal(SftpSourceStatus.Error, (await _sources.GetAsync(Tenant, source.Id))!.Status);
    }

    [Fact]
    public async Task Test_reports_an_unverified_host_key_and_offers_the_presented_one()
    {
        var result = await Service().TestAsync(Request(fingerprint: null));
        Assert.True(result.Succeeded);
        Assert.Equal(Fingerprint, result.HostKey!.Fingerprint);
        Assert.Contains(result.Checks, c => c.Name == "Host key" && c.Status == "Warning");
        Assert.DoesNotContain(_server.Files.Keys, k => k.Contains(".boldidp-test-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Test_flags_a_changed_host_key()
    {
        _server.PresentedFingerprint = "SHA256:ZZZZEfGhIjKlMnOpQrStUvWxYz0123456789abcdefg";
        var result = await Service().TestAsync(Request());
        Assert.False(result.Succeeded);
        Assert.True(result.HostKeyChanged);
    }
}
