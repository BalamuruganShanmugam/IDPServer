using BoldIdp.Application;
using BoldIdp.Application.FolderIntake;
using BoldIdp.Domain.EmailIntake;
using BoldIdp.Domain.FolderIntake;
using BoldIdp.Infrastructure.EmailIntake;
using BoldIdp.Infrastructure.FolderIntake;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace BoldIdp.UnitTests.FolderIntake;

/// <summary>S-009D watched folder rules (AC-03 to AC-10) against real temporary folders.</summary>
public sealed class FolderIntakeTests : IDisposable
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "boldidp-folder-tests", Guid.NewGuid().ToString("N"));
    private readonly string _inbox;
    private readonly ManualClock _clock = new();
    private readonly InMemoryFolderSourceRepository _sources = new();
    private readonly InMemoryEmailActivityRepository _activity = new();
    private readonly InMemoryEmailIntakeState _state = new();
    private readonly RecordingIngestor _ingestor = new();
    private readonly PhysicalFolderFileSystem _files = new();

    public FolderIntakeTests()
    {
        _inbox = Path.Combine(_root, "Invoices");
        Directory.CreateDirectory(_inbox);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Tenancy : ITenantProvider
    {
        public Guid GetTenantId() => Tenant;
    }

    private sealed class RecordingIngestor : IFolderDocumentIngestor
    {
        public List<string> Imported { get; } = new();

        public HashSet<string> Failing { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<Guid> IngestAsync(Guid tenantId, string fileName, byte[] content, CancellationToken cancellationToken = default)
        {
            if (Failing.Contains(fileName)) throw new InvalidOperationException("damaged file.");
            Imported.Add(fileName);
            return Task.FromResult(Guid.NewGuid());
        }
    }

    private IOptions<FolderIntakeOptions> Options(params string[] roots) =>
        Microsoft.Extensions.Options.Options.Create(new FolderIntakeOptions { AllowedRoots = roots.Length == 0 ? new[] { _root } : roots, MaxFileSizeMb = 1 });

    private FolderIntakeProcessor Processor(IOptions<FolderIntakeOptions>? options = null) =>
        new(_sources, _activity, _files, _ingestor, _state, options ?? Options(), _clock, NullLogger<FolderIntakeProcessor>.Instance);

    private FolderSourceService Service(IOptions<FolderIntakeOptions>? options = null) =>
        new(_sources, _activity, _files, new Tenancy(), options ?? Options(), _clock, NullLogger<FolderSourceService>.Instance);

    private static FolderSourceSettings Settings(string path, FolderAfterImport afterImport = FolderAfterImport.Move, int maxRetries = 3, string? pattern = null, bool subfolders = false) =>
        new("Scanner inbox", path, subfolders, new[] { "PDF", "JPG", "PNG" }, pattern, 30, afterImport, "Processed", "Failed", maxRetries, 5, true);

    private async Task<FolderSource> AddAsync(FolderSourceSettings settings)
    {
        var source = FolderSource.Create(Tenant, settings, _clock.Now);
        await _sources.SaveAsync(source);
        return source;
    }

    private string Write(string name, int bytes = 2_000, TimeSpan? age = null, string? folder = null)
    {
        var path = Path.Combine(folder ?? _inbox, name);
        File.WriteAllBytes(path, new byte[bytes]);
        File.SetLastWriteTimeUtc(path, (_clock.Now - (age ?? TimeSpan.FromMinutes(5))).UtcDateTime);
        return path;
    }

    private async Task<IReadOnlyList<EmailActivity>> ActivityAsync() => (await _activity.ListAsync(Tenant, null, 1, 100)).Items;

    private async Task ScanAsync(FolderSource source, IOptions<FolderIntakeOptions>? options = null) =>
        await Processor(options).RunAsync((await _sources.GetAsync(Tenant, source.Id))!);

    [Fact]
    public async Task Settled_pdf_is_imported_and_moved_to_processed()
    {
        var source = await AddAsync(Settings(_inbox));
        Write("INV-001.pdf");

        await ScanAsync(source);

        Assert.Equal(new[] { "INV-001.pdf" }, _ingestor.Imported);
        Assert.False(File.Exists(Path.Combine(_inbox, "INV-001.pdf")));
        Assert.True(File.Exists(Path.Combine(_inbox, "Processed", "INV-001.pdf")));
        var row = Assert.Single(await ActivityAsync());
        Assert.Equal(EmailActivityResult.Imported, row.Result);
        Assert.Equal("INV-001.pdf", row.From);
        Assert.Equal(FolderIntakeProcessor.ActivitySubject, row.Subject);
        Assert.NotNull((await _sources.GetAsync(Tenant, source.Id))!.LastCheckedOn);
    }

    [Fact]
    public async Task File_still_being_written_waits_for_the_settle_time()
    {
        var source = await AddAsync(Settings(_inbox));
        Write("scan.pdf", age: TimeSpan.FromSeconds(5));

        await ScanAsync(source);

        Assert.Empty(_ingestor.Imported);
        Assert.True(File.Exists(Path.Combine(_inbox, "scan.pdf")));
        Assert.Empty(await ActivityAsync());
    }

    [Fact]
    public async Task Same_name_in_processed_gets_a_number()
    {
        var source = await AddAsync(Settings(_inbox));
        Directory.CreateDirectory(Path.Combine(_inbox, "Processed"));
        File.WriteAllBytes(Path.Combine(_inbox, "Processed", "scan.pdf"), new byte[10]);
        Write("scan.pdf");

        await ScanAsync(source);

        Assert.True(File.Exists(Path.Combine(_inbox, "Processed", "scan (2).pdf")));
    }

    [Fact]
    public async Task Delete_mode_removes_the_file_after_import()
    {
        var source = await AddAsync(Settings(_inbox, FolderAfterImport.Delete));
        Write("photo.jpg");

        await ScanAsync(source);

        Assert.Equal(new[] { "photo.jpg" }, _ingestor.Imported);
        Assert.False(File.Exists(Path.Combine(_inbox, "photo.jpg")));
        Assert.False(Directory.Exists(Path.Combine(_inbox, "Processed")));
    }

    [Fact]
    public async Task Other_types_and_pattern_misses_are_skipped_once_and_left_in_place()
    {
        var source = await AddAsync(Settings(_inbox, pattern: "INV_*"));
        Write("notes.docx");
        Write("scan.pdf");

        await ScanAsync(source);
        await ScanAsync(source);

        Assert.Empty(_ingestor.Imported);
        Assert.True(File.Exists(Path.Combine(_inbox, "notes.docx")));
        Assert.True(File.Exists(Path.Combine(_inbox, "scan.pdf")));
        var rows = await ActivityAsync();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(EmailActivityResult.Skipped, r.Result));
    }

    [Fact]
    public async Task Temporary_files_are_ignored_silently()
    {
        var source = await AddAsync(Settings(_inbox));
        Write("~$draft.pdf");
        Write("scan.pdf.part");
        Write("download.crdownload");

        await ScanAsync(source);

        Assert.Empty(_ingestor.Imported);
        Assert.Empty(await ActivityAsync());
    }

    [Fact]
    public async Task Empty_and_oversized_files_go_to_failed()
    {
        var source = await AddAsync(Settings(_inbox));
        Write("empty.pdf", bytes: 0);
        Write("huge.png", bytes: 2 * 1024 * 1024);

        await ScanAsync(source);

        Assert.Empty(_ingestor.Imported);
        Assert.True(File.Exists(Path.Combine(_inbox, "Failed", "empty.pdf")));
        Assert.True(File.Exists(Path.Combine(_inbox, "Failed", "huge.png")));
        Assert.All(await ActivityAsync(), r => Assert.Equal(EmailActivityResult.Failed, r.Result));
    }

    [Fact]
    public async Task Import_failure_retries_then_moves_to_failed()
    {
        var source = await AddAsync(Settings(_inbox, maxRetries: 3));
        Write("bad.pdf");
        _ingestor.Failing.Add("bad.pdf");

        await ScanAsync(source);
        await ScanAsync(source);
        Assert.True(File.Exists(Path.Combine(_inbox, "bad.pdf")));

        await ScanAsync(source);

        Assert.False(File.Exists(Path.Combine(_inbox, "bad.pdf")));
        Assert.True(File.Exists(Path.Combine(_inbox, "Failed", "bad.pdf")));
        Assert.Contains("Moved to Failed", (await ActivityAsync())[0].Detail);
    }

    [Fact]
    public async Task Subfolders_are_scanned_only_when_asked_and_processed_is_never_rescanned()
    {
        var nested = Path.Combine(_inbox, "2026");
        Directory.CreateDirectory(nested);
        var source = await AddAsync(Settings(_inbox, subfolders: true));
        Write("top.pdf");
        Write("deep.pdf", folder: nested);

        await ScanAsync(source);
        await ScanAsync(source);

        Assert.Equal(2, _ingestor.Imported.Count);
        Assert.Contains("deep.pdf", _ingestor.Imported);
    }

    [Fact]
    public async Task Missing_folder_needs_attention()
    {
        var source = await AddAsync(Settings(_inbox));
        Directory.Delete(_inbox, recursive: true);

        await ScanAsync(source);

        var stored = (await _sources.GetAsync(Tenant, source.Id))!;
        Assert.Equal(FolderSourceStatus.NeedsAttention, stored.Status);
        Assert.Contains("Folder not found", stored.ConnectionError);
        Assert.False(stored.IsDue(_clock.Now.AddHours(1)));
    }

    [Fact]
    public async Task Folder_outside_the_allowed_roots_is_never_read()
    {
        var other = Path.Combine(_root, "Other");
        Directory.CreateDirectory(other);
        var source = await AddAsync(Settings(_inbox));
        Write("scan.pdf");

        await ScanAsync(source, Options(other));

        Assert.Empty(_ingestor.Imported);
        Assert.Contains("outside the allowed folders", (await _sources.GetAsync(Tenant, source.Id))!.ConnectionError);
    }

    [Fact]
    public async Task Service_creates_a_folder_inside_the_roots_and_rejects_others()
    {
        var service = Service();
        var created = await service.CreateAsync(new FolderSourceRequest { Name = "Scanner", Path = _inbox, FileTypes = new[] { "PDF" } });
        Assert.Equal("Active", created.Status);

        var outside = await Assert.ThrowsAsync<FolderSourceValidationException>(() =>
            Service(Options(Path.Combine(_root, "Other"))).CreateAsync(new FolderSourceRequest { Name = "x", Path = _inbox, FileTypes = new[] { "PDF" } }));
        Assert.Equal("path", outside.Errors[0].Field);

        var duplicate = await Assert.ThrowsAsync<FolderSourceValidationException>(() =>
            service.CreateAsync(new FolderSourceRequest { Name = "Again", Path = _inbox + Path.DirectorySeparatorChar, FileTypes = new[] { "PDF" } }));
        Assert.Contains("already watched", duplicate.Errors[0].Message);

        var missing = await Assert.ThrowsAsync<FolderSourceValidationException>(() =>
            service.CreateAsync(new FolderSourceRequest { Name = "Gone", Path = Path.Combine(_root, "Nope"), FileTypes = new[] { "PDF" } }));
        Assert.Contains("not found", missing.Errors[0].Message);
    }

    [Fact]
    public async Task Service_rejects_unsupported_types_and_bad_folder_names()
    {
        var error = await Assert.ThrowsAsync<FolderSourceValidationException>(() => Service().CreateAsync(new FolderSourceRequest
        {
            Name = "Scanner",
            Path = _inbox,
            FileTypes = new[] { "TIFF" },
            ProcessedFolder = "a\\b",
            FailedFolder = "Failed"
        }));
        Assert.Contains(error.Errors, e => e.Field == "fileTypes");
        Assert.Contains(error.Errors, e => e.Field == "processedFolder");
    }

    [Fact]
    public async Task Test_reports_checks_and_waiting_files_without_touching_them()
    {
        Write("a.pdf");
        Write("b.txt");

        var result = await Service().TestAsync(new FolderSourceRequest { Name = "Scanner", Path = _inbox, FileTypes = new[] { "PDF" } });

        Assert.True(result.Succeeded);
        Assert.Contains(result.Checks, c => c.Name == "Files waiting" && c.Detail!.StartsWith("1 matching file"));
        Assert.True(File.Exists(Path.Combine(_inbox, "a.pdf")));
        Assert.Empty(_ingestor.Imported);
    }

    [Fact]
    public void Browse_lists_roots_then_subfolders()
    {
        var service = Service();
        var roots = service.Browse(null);
        Assert.Contains(roots.Folders, f => string.Equals(f.TrimEnd(Path.DirectorySeparatorChar), _root, StringComparison.OrdinalIgnoreCase));

        var children = service.Browse(_root);
        Assert.Contains(children.Folders, f => f.EndsWith("Invoices", StringComparison.OrdinalIgnoreCase));
        Assert.Null(children.Parent);

        Assert.Throws<FolderSourceValidationException>(() => service.Browse(Path.GetTempPath()));
    }

    [Fact]
    public async Task Check_again_clears_the_error_and_makes_the_folder_due()
    {
        var source = await AddAsync(Settings(_inbox));
        Directory.Delete(_inbox, recursive: true);
        await ScanAsync(source);
        Directory.CreateDirectory(_inbox);

        var dto = await Service().CheckAgainAsync(source.Id);

        Assert.Equal("Active", dto.Status);
        Assert.True((await _sources.GetAsync(Tenant, source.Id))!.IsDue(_clock.Now));
    }

    [Theory]
    [InlineData("~$report.pdf", true)]
    [InlineData(".hidden.pdf", true)]
    [InlineData("scan.pdf.tmp", true)]
    [InlineData("scan.part", true)]
    [InlineData("scan.pdf", false)]
    public void Temporary_names(string name, bool expected) => Assert.Equal(expected, FolderIntakeRules.IsTemporary(name));

    [Theory]
    [InlineData("INV_001.pdf", "INV_*", true)]
    [InlineData("inv_001.PDF", "INV_*.pdf", true)]
    [InlineData("PO_001.pdf", "INV_*", false)]
    [InlineData("anything.png", null, true)]
    [InlineData("a1.pdf", "a?.pdf", true)]
    public void Name_patterns(string name, string? pattern, bool expected) => Assert.Equal(expected, FolderIntakeRules.MatchesPattern(name, pattern));

    [Theory]
    [InlineData("scan.pdf", "PDF")]
    [InlineData("photo.JPEG", "JPG")]
    [InlineData("photo.jpg", "JPG")]
    [InlineData("image.png", "PNG")]
    [InlineData("image.tiff", null)]
    public void File_types(string name, string? expected) => Assert.Equal(expected, FolderIntakeRules.TypeOf(name));

    [Fact]
    public void Network_shares_and_parent_segments_are_rejected()
    {
        Assert.Contains("Network shares", FolderIntakeRules.PathShapeError(@"\\server\scans"));
        Assert.NotNull(FolderIntakeRules.PathShapeError("relative\\folder"));
        Assert.NotNull(FolderIntakeRules.PathShapeError(Path.Combine(Path.GetTempPath(), "..", "x")));
    }
}
