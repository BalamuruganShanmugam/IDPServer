using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Queue;
using BoldIdp.Domain.Processing;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application;
using DocumentContext = BoldIdp.Domain.DocumentContext;
using DocumentStatus = BoldIdp.Domain.DocumentStatus;
using ProcessingStage = BoldIdp.Domain.ProcessingStage;
using BoldIdp.Domain.Exports;
using BoldIdp.Domain.Integrations;
using BoldIdp.Domain.Reviews;
using BoldIdp.Infrastructure;
using BoldIdp.Infrastructure.Persistence;
using BoldIdp.Infrastructure.Repositories.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using static BoldIdp.UnitTests.Reviews.ReviewTestSupport;

namespace BoldIdp.UnitTests.Persistence;

/// <summary>
/// Runs the repository contracts against a real PostgreSQL database (migrations applied, fresh database per test class).
/// Skipped without a test database, see <see cref="PostgresFactAttribute"/>.
/// </summary>
public sealed class DatabaseRepositoryTests : IAsyncLifetime
{
    private readonly string _database = "boldidp_test_" + Guid.NewGuid().ToString("N");
    private ServiceProvider? _services;

    public async Task InitializeAsync()
    {
        var options = new DatabaseOptions { Provider = "PostgreSql", ConnectionString = TestPostgres.Server + ";Database=" + _database, ApplyMigrationsOnStartup = true };
        var services = new ServiceCollection();
        services.AddSingleton<IOptions<DatabaseOptions>>(Options.Create(options));
        services.AddDbContextFactory<PostgreSqlBoldIdpDbContext>(b => b.UseNpgsql(options.ConnectionString));
        services.AddSingleton<IDbContextFactory<BoldIdpDbContext>, BoldIdpDbContextFactoryForTests>();
        services.AddSingleton<PersistenceSerializer>();
        services.AddSingleton<Microsoft.Extensions.Logging.ILogger<PersistentStateStore>>(NullLogger<PersistentStateStore>.Instance);
        services.AddSingleton<PersistentStateStore>();
        services.AddSingleton<IReviewRepository, DatabaseReviewRepository>();
        services.AddSingleton<IProcessingJobRepository, DatabaseProcessingJobRepository>();
        services.AddSingleton<IReviewAuditRepository, DatabaseReviewAuditRepository>();
        services.AddSingleton<ISchemaPackageSource>(_ => new SystemSchemaPackageLibrary());
        services.AddSingleton<ISchemaPackageRepository, DatabaseSchemaPackageRepository>();
        services.AddSingleton<IIntegrationSourceRepository, DatabaseIntegrationSourceRepository>();
        services.AddSingleton<BoldIdp.Application.Abstractions.ISecretProtector>(new BoldIdp.Infrastructure.Integrations.AesGcmSecretProtector(new byte[32]));
        services.AddSingleton<IIntegrationDestinationRepository, DatabaseIntegrationDestinationRepository>();
        services.AddSingleton<BoldIdp.Application.Abstractions.Repositories.IDocumentRepository, DatabaseDocumentRecordRepository>();
        services.AddSingleton<BoldIdp.Domain.IDocumentExtractionRepository, DatabaseDocumentExtractionRepository>();
        _services = services.BuildServiceProvider();
        await _services!.GetRequiredService<PersistentStateStore>().EnsureDatabaseReadyAsync();
    }

    public async Task DisposeAsync()
    {
        if (_services is null) return;
        await using (var db = await _services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>().CreateDbContextAsync())
        {
            await db.Database.EnsureDeletedAsync();
        }

        await _services!.DisposeAsync();
    }

    [PostgresFact]
    public async Task Review_Update_Succeeds_Once_And_A_Stale_Writer_Gets_A_Conflict()
    {
        var reviews = _services!.GetRequiredService<IReviewRepository>();
        var created = InReview();
        await reviews.SaveAsync(created);

        // Two "server instances" load the same review (separate repository + objects, same database).
        var instanceB = new DatabaseReviewRepository(
            _services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>(),
            _services!.GetRequiredService<PersistentStateStore>());
        var a = (await reviews.GetAsync(created.TenantId, created.Id))!;
        var b = (await instanceB.GetAsync(created.TenantId, created.Id))!;

        a.SaveDraft(UserA, Array.Empty<FieldChange>(), "from A", LockDuration, Now);
        Assert.True(await reviews.UpdateAsync(a));

        b.SaveDraft(UserA, Array.Empty<FieldChange>(), "from B", LockDuration, Now);
        await Assert.ThrowsAsync<BoldIdp.Application.Reviews.Errors.ReviewConcurrencyException>(() => instanceB.UpdateAsync(b));

        var stored = (await reviews.GetAsync(created.TenantId, created.Id))!;
        Assert.Equal("from A", stored.DraftData?.Notes);

        // After reloading, the second writer can save again; a repeated save by the same instance keeps working.
        var reloaded = (await instanceB.GetAsync(created.TenantId, created.Id))!;
        reloaded.SaveDraft(UserA, Array.Empty<FieldChange>(), "from B again", LockDuration, Now);
        Assert.True(await instanceB.UpdateAsync(reloaded));
        reloaded.SaveDraft(UserA, Array.Empty<FieldChange>(), "from B third", LockDuration, Now);
        Assert.True(await instanceB.UpdateAsync(reloaded));
        Assert.False(await reviews.UpdateAsync(InReview()));
    }

    [PostgresFact]
    public async Task Two_Instances_Racing_For_A_Lock_Only_One_Wins_And_Session_Columns_Persist()
    {
        var reviews = _services!.GetRequiredService<IReviewRepository>();
        var created = NewReview();
        await reviews.SaveAsync(created);
        var instanceB = new DatabaseReviewRepository(
            _services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>(),
            _services!.GetRequiredService<PersistentStateStore>());
        var a = (await reviews.GetAsync(created.TenantId, created.Id))!;
        var b = (await instanceB.GetAsync(created.TenantId, created.Id))!;

        a.AcquireLock(UserA, LockDuration, Now);
        Assert.True(await reviews.UpdateAsync(a));
        b.AcquireLock(UserB, LockDuration, Now);
        await Assert.ThrowsAsync<BoldIdp.Application.Reviews.Errors.ReviewConcurrencyException>(() => instanceB.UpdateAsync(b));

        var stored = (await reviews.GetAsync(created.TenantId, created.Id))!;
        Assert.Equal(UserA, stored.Lock!.LockedBy);
        Assert.Equal(a.Lock!.SessionId, stored.Lock.SessionId);
        Assert.Equal(1, stored.Lock.Generation);
        Assert.Contains(created.Id, (await reviews.ListLockedAsync()).Select(x => x.ReviewId));
    }

    [PostgresFact]
    public async Task Audit_Sequence_Is_Unique_And_Ordered_And_Filters_By_Tenant()
    {
        var audit = _services!.GetRequiredService<IReviewAuditRepository>();
        var review = Guid.NewGuid();
        ReviewAudit Entry(string type, Guid tenant) => new(Guid.NewGuid(), review, tenant, type, UserA, Now, new Dictionary<string, string> { ["k"] = "v" });
        var a = await audit.StoreAuditAsync(Entry("A", Tenant));
        var b = await audit.StoreAuditAsync(Entry("B", Tenant));
        await audit.StoreAuditAsync(Entry("C", Guid.NewGuid()));
        Assert.True(b.Sequence > a.Sequence);
        var history = await audit.GetAuditHistoryAsync(Tenant, review);
        Assert.Equal(new[] { "A", "B" }, history.Select(e => e.EventType));
        Assert.Equal(2, await audit.CountAuditEntriesAsync(Tenant, new ReviewAuditQuery(ReviewId: review)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => audit.StoreAuditAsync(a));
    }

    [PostgresFact]
    public async Task SchemaPackages_Seed_System_Library_And_Reject_Duplicate_Names()
    {
        var packages = _services!.GetRequiredService<ISchemaPackageRepository>();
        var listed = await packages.ListAsync();
        Assert.NotEmpty(listed);
        var existing = listed[0].Package;
        await Assert.ThrowsAsync<DuplicatePackageNameException>(() => packages.AddAsync(existing));
    }

    [PostgresFact]
    public async Task IntegrationSource_Create_Update_Conflict_And_Name_Check()
    {
        var sources = _services!.GetRequiredService<IIntegrationSourceRepository>();
        var tenant = Guid.NewGuid();
        var created = await sources.CreateAsync(new IntegrationSource { TenantId = tenant, Name = "My Source", SourceType = IntegrationSourceType.WebUpload });
        Assert.Equal(1, created.Version);
        Assert.True(await sources.NameExistsAsync("my source", tenant));
        Assert.False(await sources.NameExistsAsync("my source", tenant, excludeId: created.Id));
        Assert.False(await sources.NameExistsAsync("my source", Guid.NewGuid()));

        var stale = (await sources.GetByIdAsync(created.Id, tenant))!;
        var fresh = (await sources.GetByIdAsync(created.Id, tenant))!;
        fresh.Notes = "changed";
        await sources.UpdateAsync(fresh);
        await Assert.ThrowsAsync<InvalidOperationException>(() => sources.UpdateAsync(stale));
        Assert.Equal(2, (await sources.GetByIdAsync(created.Id, tenant))!.Version);
        await sources.DeleteAsync(created.Id, tenant);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => sources.DeleteAsync(created.Id, tenant));
    }

    private T Instance<T>(Func<IDbContextFactory<BoldIdpDbContext>, PersistenceSerializer, PersistentStateStore, T> make) =>
        make(_services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>(), _services!.GetRequiredService<PersistenceSerializer>(), _services!.GetRequiredService<PersistentStateStore>());

    [PostgresFact]
    public async Task Outbox_Delivers_Each_Event_Once_Across_Two_Instances_And_Redelivers_After_A_Crash()
    {
        var a = Instance((c, s, st) => new DatabaseReviewEventOutbox(c, s, st));
        var b = Instance((c, s, st) => new DatabaseReviewEventOutbox(c, s, st));
        var t = Now;
        for (var i = 0; i < 6; i++)
        {
            await a.PublishAsync(new ReviewRejected(Guid.NewGuid(), Tenant, UserA, "r" + i, "n", t));
        }

        // Two consumers (two servers) read at the same time: together they see each event exactly once.
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var seen = new System.Collections.Concurrent.ConcurrentBag<Guid>();
        async Task Consume(DatabaseReviewEventOutbox outbox)
        {
            try
            {
                await foreach (var e in outbox.ReadAllAsync(stop.Token))
                {
                    seen.Add(e.ReviewId);
                    if (seen.Count >= 6) stop.CancelAfter(1500);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        await Task.WhenAll(Consume(a), Consume(b));
        Assert.Equal(6, seen.Count);
        Assert.Equal(6, seen.Distinct().Count());

        // Crash: an instance takes an event and never reports it done. After the lease runs out another instance gets it again.
        var lost = new ReviewRejected(Guid.NewGuid(), Tenant, UserA, "lost", "n", t);
        await a.PublishAsync(lost);
        using var stopA = new CancellationTokenSource();
        await using (var enumerator = a.ReadAllAsync(stopA.Token).GetAsyncEnumerator(stopA.Token))
        {
            Assert.True(await enumerator.MoveNextAsync());
            Assert.Equal(lost.ReviewId, enumerator.Current.ReviewId); // claimed, "crashes" here without asking for the next one
        }

        await using var db = await _services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>().CreateDbContextAsync();
        await db.ReviewEventOutbox.Where(x => x.ReviewId == lost.ReviewId).ExecuteUpdateAsync(set => set.SetProperty(x => x.ClaimedUntilUtc, DateTime.UtcNow.AddMinutes(-1)));
        using var stopB = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var again = b.ReadAllAsync(stopB.Token).GetAsyncEnumerator(stopB.Token);
        Assert.True(await again.MoveNextAsync());
        Assert.Equal(lost.ReviewId, again.Current.ReviewId);
    }

    [PostgresFact]
    public async Task Failed_Event_And_Dead_Letter_Stores_Round_Trip_And_Are_Tenant_Scoped()
    {
        var failed = Instance((c, s, st) => new DatabaseReviewFailedEventStore(c, s, st));
        var dead = Instance((c, s, st) => new DatabaseReviewDeadLetterStore(c, s, st));
        var review = Guid.NewGuid();
        var evt = new ReviewRejected(review, Tenant, UserA, "bad", "n", Now);
        var record = new BoldIdp.Application.Reviews.Audit.FailedEventRecord { Event = evt, CorrelationId = "c", Error = "boom", ErrorType = "IOException" };
        await failed.RecordAsync(record);

        var pending = Assert.Single(await failed.ListRetryableAsync());
        Assert.Equal(review, pending.Event.ReviewId);
        Assert.Equal("boom", pending.Error);
        Assert.IsType<ReviewRejected>(pending.Event);

        pending.Attempts = 3;
        pending.State = BoldIdp.Application.Reviews.Audit.FailedEventState.Republished;
        await failed.UpdateAsync(pending);
        Assert.Empty(await failed.ListRetryableAsync());
        Assert.Single(await failed.GetFailedEventsAsync(Tenant, review));
        Assert.Empty(await failed.GetFailedEventsAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<ArgumentException>(() => failed.GetFailedEventsAsync(Guid.Empty));

        await dead.AddAsync(new BoldIdp.Application.Reviews.Audit.ReviewDeadLetter { Event = evt, Reason = "x", ErrorType = "e", LastError = "l", Attempts = 5 });
        var letter = Assert.Single(await dead.GetDeadLettersAsync(Tenant));
        Assert.Equal(5, letter.Attempts);
        Assert.Empty(await dead.GetDeadLettersAsync(Guid.NewGuid()));
    }

    [PostgresFact]
    public async Task Intake_Sources_Survive_A_Restart_And_Stay_In_Their_Tenant()
    {
        var other = Guid.NewGuid();
        var email = BoldIdp.Domain.EmailIntake.EmailSource.Create(Tenant, BoldIdp.UnitTests.EmailIntake.EmailSourceRulesTests.Microsoft365(s => s), DateTimeOffset.UtcNow);
        email.MarkNeedsAttention("Sign-in expired.", DateTimeOffset.UtcNow);
        await Instance((c, _, st) => new DatabaseEmailSourceRepository(c, st)).SaveAsync(email);
        var settings = new BoldIdp.Domain.SftpIntake.SftpSourceSettings("Invoices", null, "sftp.example", 22, "user", BoldIdp.Domain.SftpIntake.SftpAuthMethod.Password, null, "/in", false, BoldIdp.Domain.SftpIntake.SftpAfterImport.Move, "/done", "/failed", 5);
        var sftp = BoldIdp.Domain.SftpIntake.SftpSource.Create(Tenant, settings, new("protected", null, null, null), true, DateTimeOffset.UtcNow);
        await Instance((c, _, st) => new DatabaseSftpSourceRepository(c, st)).SaveAsync(sftp);

        // New repository objects, as after a restart.
        var emails = Instance((c, _, st) => new DatabaseEmailSourceRepository(c, st));
        var sftps = Instance((c, _, st) => new DatabaseSftpSourceRepository(c, st));

        var reloaded = (await emails.GetAsync(Tenant, email.Id))!;
        Assert.Equal("Supplier invoices", reloaded.Name);
        Assert.Equal(BoldIdp.Domain.EmailIntake.EmailSourceStatus.NeedsAttention, reloaded.Status);
        Assert.Equal(BoldIdp.Domain.EmailIntake.AfterImportAction.MarkReadAndMove, reloaded.AfterImport);
        Assert.Equal(email.CreatedOn, reloaded.CreatedOn);
        Assert.Equal(sftp.ToSnapshot(), Assert.Single(await sftps.ListAllAsync()).ToSnapshot());
        Assert.Null(await sftps.GetAsync(other, sftp.Id));
        Assert.Empty(await sftps.ListAsync(other));
        Assert.False(await sftps.DeleteAsync(other, sftp.Id));
        Assert.True(await sftps.DeleteAsync(Tenant, sftp.Id));
        Assert.Empty(await sftps.ListAllAsync());
        Assert.Single(await emails.ListAsync(Tenant));
    }

    [PostgresFact]
    public async Task Mailbox_Token_Is_Encrypted_And_A_Lost_Key_Ring_Asks_For_A_New_Sign_In()
    {
        var keys = new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider();
        var connection = new BoldIdp.Application.EmailIntake.MailboxConnection(Guid.NewGuid(), Tenant, BoldIdp.Domain.EmailIntake.EmailSourceType.Gmail, "ap@example.com", "secret-refresh-token", "s", DateTimeOffset.UtcNow, null);
        await Instance((c, _, st) => new DatabaseMailboxConnectionStore(c, st, keys)).SaveAsync(connection);

        await using (var db = await _services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>().CreateDbContextAsync())
        {
            Assert.DoesNotContain("secret-refresh-token", (await db.Entities.SingleAsync(x => x.Kind == "mailbox-connection")).Payload);
        }

        Assert.Equal("secret-refresh-token", (await Instance((c, _, st) => new DatabaseMailboxConnectionStore(c, st, keys)).GetAsync(Tenant, connection.Id))!.RefreshToken);
        var lost = Instance((c, _, st) => new DatabaseMailboxConnectionStore(c, st, new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider()));
        Assert.Equal(string.Empty, Assert.Single(await lost.ListAllAsync()).RefreshToken);
    }

    [PostgresFact]
    public async Task Import_Ledgers_Remember_Per_Source_Until_The_Source_Is_Forgotten()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var messageId = new string('m', 500);
        var ledger = Instance((c, _, st) => new DatabaseEmailImportLedger(c, st));
        await ledger.AddAsync(a, messageId, DateTimeOffset.UtcNow);
        await ledger.AddAsync(a, messageId, DateTimeOffset.UtcNow);
        await ledger.AddAsync(b, messageId, DateTimeOffset.UtcNow);
        Assert.True(await ledger.ContainsAsync(a, messageId));
        Assert.False(await ledger.ContainsAsync(a, messageId.ToUpperInvariant()));
        await ledger.ForgetSourceAsync(a);
        Assert.False(await ledger.ContainsAsync(a, messageId));
        Assert.True(await ledger.ContainsAsync(b, messageId));

        var files = Instance((c, _, st) => new DatabaseSftpLedger(c, st));
        Assert.Empty(await files.LoadAsync(a));
        var entry = new BoldIdp.Domain.SftpIntake.SftpLedgerEntry(a, "x.pdf", 10, 1, BoldIdp.Domain.SftpIntake.SftpLedgerStatus.Seen, DateTimeOffset.UtcNow, 0, null, null, null, DateTimeOffset.UtcNow);
        await files.ReplaceAsync(a, new[] { entry });
        Assert.Equal(entry, Assert.Single(await files.LoadAsync(a)));
        await files.DeleteSourceAsync(a);
        Assert.Empty(await files.LoadAsync(a));
    }

    [PostgresFact]
    public async Task Intake_Lock_Has_One_Holder_Across_Instances_And_Frees_On_Dispose_Or_Expiry()
    {
        var one = Instance((c, _, st) => new DatabaseIntakeSourceLock(c, st));
        var two = Instance((c, _, st) => new DatabaseIntakeSourceLock(c, st));
        var source = Guid.NewGuid();

        var held = one.TryAcquire(source);
        Assert.NotNull(held);
        Assert.Null(two.TryAcquire(source));
        held!.Dispose();
        var second = two.TryAcquire(source);
        Assert.NotNull(second);

        // A crashed holder never disposes: once its lease is in the past, the other instance can take over.
        await using (var db = await _services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>().CreateDbContextAsync())
        {
            await db.Entities.Where(x => x.Kind == "intake-lock").ExecuteUpdateAsync(set => set.SetProperty(x => x.UpdatedAtUtc, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }

        var takeover = one.TryAcquire(source);
        Assert.NotNull(takeover);
        second!.Dispose(); // the old holder disposing late must not free the new holder's lock
        Assert.Null(two.TryAcquire(source));
        takeover!.Dispose();
    }

    [PostgresFact]
    public async Task Export_Lock_Has_One_Holder_Across_Instances_And_Frees_On_Dispose_Or_Expiry()
    {
        var one = Instance((c, s, st) => new DatabaseExportExecutionLock(c, st));
        var two = Instance((c, s, st) => new DatabaseExportExecutionLock(c, st));
        var job = Guid.NewGuid();

        var held = one.TryAcquire(job);
        Assert.NotNull(held);
        Assert.Null(two.TryAcquire(job));
        held!.Dispose();
        var second = two.TryAcquire(job);
        Assert.NotNull(second);

        // A crashed holder never disposes: once its lease is in the past, the other instance can take over.
        await using (var db = await _services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>().CreateDbContextAsync())
        {
            await db.ExportExecutionLocks.Where(x => x.ExportJobId == job).ExecuteUpdateAsync(set => set.SetProperty(x => x.ExpiresAtUtc, DateTime.UtcNow.AddMinutes(-1)));
        }

        var takeover = one.TryAcquire(job);
        Assert.NotNull(takeover);
        takeover!.Dispose();
        second!.Dispose(); // the old holder disposing late must not remove the new holder's lock
    }

    [PostgresFact]
    public async Task Export_Job_Is_Unique_Per_Document_And_Survives_A_New_Repository_Instance()
    {
        var jobs = Instance((c, s, st) => new DatabaseExportJobRepository(c, st));
        var doc = Guid.NewGuid();
        var first = BoldIdp.Domain.Exports.ExportJob.CreatePending(doc, "schema", "m", "1", "dest", "c1", "{}", "H", "t", Now);
        await jobs.SaveAsync(first);
        await jobs.SaveAsync(BoldIdp.Domain.Exports.ExportJob.CreatePending(doc, "schema", "m", "1", "dest", "c2", "{}", "H", "t", Now)); // second create for the same document is ignored

        var otherInstance = Instance((c, s, st) => new DatabaseExportJobRepository(c, st));
        var stored = Assert.Single(await otherInstance.GetByDocumentAsync(doc));
        Assert.Equal(first.Id, stored.Id);

        stored.Queue(Now);
        await otherInstance.SaveAsync(stored);
        Assert.Equal(BoldIdp.Domain.Exports.ExportStatus.Queued, (await jobs.GetAsync(first.Id))!.Status);
        Assert.Single(await jobs.GetByStatusAsync(BoldIdp.Domain.Exports.ExportStatus.Queued));
    }

    [PostgresFact]
    public async Task Every_Destination_Keeps_Its_Own_Export_Of_A_Document()
    {
        var jobs = Instance((c, s, st) => new DatabaseExportJobRepository(c, st));
        var doc = Guid.NewGuid();
        await jobs.SaveAsync(ExportJob.CreatePending(doc, "schema", "m", "1", "destination-a", "c1", "{}", "H", "t", Now));
        await jobs.SaveAsync(ExportJob.CreatePending(doc, "schema", "m", "1", "destination-b", "c2", "{}", "H", "t", Now.AddSeconds(1)));
        await jobs.SaveAsync(ExportJob.CreatePending(doc, "schema", "m", "1", "destination-b", "c3", "{}", "H", "t", Now.AddSeconds(2))); // same destination again: ignored
        Assert.Equal(["destination-a", "destination-b"], (await jobs.GetByDocumentAsync(doc)).Select(j => j.DestinationId));

        // An error that belongs to no destination is always recorded, whatever is already stored for the document.
        await jobs.SaveAsync(ExportJob.CreateFailedPermanent(doc, "schema", null, null, null, "c4", "ValidationFailed", "t", Now.AddSeconds(3)));
        await jobs.SaveAsync(ExportJob.CreateFailedPermanent(doc, "schema", null, null, null, "c5", "PayloadGenerationFailure", "t", Now.AddSeconds(4)));
        Assert.Equal(["ValidationFailed", "PayloadGenerationFailure"], (await jobs.GetByStatusAsync(ExportStatus.FailedPermanent)).Select(j => j.FailureReason));
    }

    [PostgresFact]
    public async Task The_Saved_Mapping_Of_An_Export_Changes_Only_When_Asked()
    {
        var jobs = Instance((c, s, st) => new DatabaseExportJobRepository(c, st));
        var older = ExportJob.CreatePending(Guid.NewGuid(), "schema", "m", "1", "d", "c", "{}", "H", "t", Now);
        var newer = ExportJob.CreatePending(Guid.NewGuid(), "schema", "m", "1", "d", "c", "{}", "H", "t", Now, "{\"a\":1}");
        await jobs.SaveAsync(older);
        await jobs.SaveAsync(newer);

        await jobs.SaveMissingMappingAsync("d", "schema", "{\"b\":2}");
        Assert.Equal("{\"b\":2}", (await jobs.GetAsync(older.Id))!.MappingSnapshot);
        Assert.Equal("{\"a\":1}", (await jobs.GetAsync(newer.Id))!.MappingSnapshot);

        // The scheduler holds a copy read before the change: saving its status must not put the old mapping back.
        newer.Queue(Now);
        await jobs.ReplaceMappingAsync(newer.Id, "{\"c\":3}");
        await jobs.SaveAsync(newer);
        var stored = (await jobs.GetAsync(newer.Id))!;
        Assert.Equal((ExportStatus.Queued, "{\"c\":3}"), (stored.Status, stored.MappingSnapshot));

        // A delivered export keeps what it was sent with.
        newer.StartExecution(Now);
        newer.MarkExported(Now);
        await jobs.SaveAsync(newer);
        await jobs.ReplaceMappingAsync(newer.Id, "{\"d\":4}");
        Assert.Equal("{\"c\":3}", (await jobs.GetAsync(newer.Id))!.MappingSnapshot);
        Assert.Equal([older.Id], (await jobs.UnfinishedAsync("d")).Select(j => j.Id));
    }

    [PostgresFact]
    public async Task Email_Intake_Store_Keeps_Handled_Keys_And_Allows_One_Run_At_A_Time_Across_Instances()
    {
        var one = Instance((c, s, st) => new DatabaseEmailIntakeRunStore(c, st));
        var two = Instance((c, s, st) => new DatabaseEmailIntakeRunStore(c, st));
        var source = Guid.NewGuid();

        Assert.False(await one.IsHandledAsync(source, "msg-1"));
        await one.MarkHandledAsync(source, "msg-1");
        await one.MarkHandledAsync(source, "msg-1"); // marking twice is harmless
        Assert.True(await two.IsHandledAsync(source, "msg-1"));

        Assert.True(one.TryBeginRun(source));
        Assert.False(two.TryBeginRun(source));
        one.EndRun(source);
        Assert.True(two.TryBeginRun(source));
        two.EndRun(source);

        two.RequestRun(source);
        Assert.Equal(new[] { source }, one.TakeRequestedRuns());
        Assert.Empty(two.TakeRequestedRuns());

        for (var i = 0; i < 3; i++)
        {
            await one.SaveRunAsync(new BoldIdp.Domain.Integrations.IntegrationSyncJob { IntegrationSourceId = source, Status = "Run" + i });
        }

        var runs = await two.GetRunsAsync(source, 10);
        Assert.Equal(3, runs.Count);
        Assert.Equal("Run2", runs[0].Status); // newest first
    }

    [PostgresFact]
    public async Task Second_Active_Review_For_The_Same_Extraction_Is_Refused_Even_From_Another_Instance()
    {
        var reviews = _services!.GetRequiredService<IReviewRepository>();
        var instanceB = Instance((c, s, st) => new DatabaseReviewRepository(c, st));
        var first = InReview();
        await reviews.SaveAsync(first);

        // Same extraction, saved through a second server's repository: the unique index refuses it.
        var duplicate = Review.Create(first.TenantId, Guid.NewGuid(), first.ExtractionId, "Dup.pdf", "Invoice", null, null,
            new[] { ReviewReason.LowConfidence }, first.OriginalFields, Now);
        await Assert.ThrowsAsync<DuplicateActiveReviewException>(() => instanceB.SaveAsync(duplicate));

        Assert.True(await reviews.HasActiveForExtractionAsync(first.TenantId, first.ExtractionId));
        Assert.True(await reviews.HasActiveForDocumentAsync(first.TenantId, first.DocumentId));
        Assert.False(await reviews.HasActiveForExtractionAsync(first.TenantId, Guid.NewGuid()));
    }

    [PostgresFact]
    public async Task Queue_And_Stats_Run_In_The_Database_And_Match_The_In_Memory_Rules()
    {
        var reviews = _services!.GetRequiredService<IReviewRepository>();
        var made = new List<Review>();
        for (var i = 0; i < 7; i++)
        {
            var reason = i % 3 == 0 ? ReviewReason.MissingRequiredField : ReviewReason.LowConfidence;
            var r = Review.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), $"Doc_{(char)('A' + (i % 4))}{i}.pdf", "Invoice", null, null,
                new[] { reason, ReviewReason.ManualReviewRequired }, NewReview().OriginalFields, Now.AddMinutes(i));
            await reviews.SaveAsync(r);
            made.Add(r);
        }

        var all = await reviews.ListAsync(Tenant);
        var statuses = new[] { ReviewStatus.NeedsReview, ReviewStatus.InReview };
        var none = Array.Empty<ReviewReason>();

        foreach (var (sort, desc) in new[] { ((string?)null, true), (null, false), ("updatedat", true), ("issuecount", false), ("confidence", true), ("documentname", true), ("documentname", false), ("priority", true), ("priority", false) })
        {
            var criteria = new ReviewQueueCriteria(statuses, none, null, null, null, null, sort, desc, 1, 50);
            var db = await reviews.QueryQueueAsync(Tenant, criteria);
            var expected = ReviewQueueOrdering.Order(ReviewQueueFilter.Apply(all, statuses, none, null, null, null, null), sort, desc).Select(r => r.Id).ToArray();
            Assert.Equal(expected, db.Items.Select(r => r.Id).ToArray());
            Assert.Equal(expected.Length, db.Total);
        }

        // Paging happens in the database: page 2 of size 3 is the next 3 of the same order, total stays the full count.
        var page2 = await reviews.QueryQueueAsync(Tenant, new ReviewQueueCriteria(statuses, none, null, null, null, null, "documentname", false, 2, 3));
        var expectedPage = ReviewQueueOrdering.Order(all, "documentname", false).Skip(3).Take(3).Select(r => r.Id).ToArray();
        Assert.Equal(expectedPage, page2.Items.Select(r => r.Id).ToArray());
        Assert.Equal(7, page2.Total);

        // Reason filter and search (case-insensitive, with % and _ treated as plain text).
        var byReason = await reviews.QueryQueueAsync(Tenant, new ReviewQueueCriteria(statuses, new[] { ReviewReason.MissingRequiredField }, null, null, null, null, null, true, 1, 50));
        Assert.Equal(all.Count(r => r.ReviewReason == ReviewReason.MissingRequiredField || r.Reasons.Contains(ReviewReason.MissingRequiredField)), byReason.Total);
        var bySearch = await reviews.QueryQueueAsync(Tenant, new ReviewQueueCriteria(statuses, none, null, "doc_a", null, null, null, true, 1, 50));
        Assert.Equal(all.Count(r => r.DocumentName.Contains("doc_a", StringComparison.OrdinalIgnoreCase)), bySearch.Total);
        var literal = await reviews.QueryQueueAsync(Tenant, new ReviewQueueCriteria(statuses, none, null, "%", null, null, null, true, 1, 50));
        Assert.Equal(0, literal.Total);

        // Another tenant sees nothing.
        var other = await reviews.QueryQueueAsync(Guid.NewGuid(), new ReviewQueueCriteria(statuses, none, null, null, null, null, null, true, 1, 50));
        Assert.Equal(0, other.Total);

        // Stats come from the database and agree with the in-memory rules.
        var stats = await reviews.GetStatsAsync(Tenant);
        Assert.Equal(7, stats.ByStatus[ReviewStatus.NeedsReview]);
        Assert.Equal(all.Count(r => r.ReviewReason == ReviewReason.ManualReviewRequired || r.Reasons.Contains(ReviewReason.ManualReviewRequired)), stats.ByReason[ReviewReason.ManualReviewRequired]);
        Assert.Equal(all.Min(r => r.CreatedAt), stats.OldestNeedsReviewAt);
    }

    [PostgresFact]
    public async Task Job_Queue_Hands_Each_Job_To_One_Worker_Reclaims_A_Dead_Workers_Job_And_Skips_Finished_Ones()
    {
        var jobs = _services!.GetRequiredService<IProcessingJobRepository>();
        var a = Instance((c, s, st) => new Bold.IDP.Infrastructure.Queues.DatabaseBackgroundJobQueue(c, st));
        var b = Instance((c, s, st) => new Bold.IDP.Infrastructure.Queues.DatabaseBackgroundJobQueue(c, st));
        Assert.True(a.ReclaimsUnfinishedJobs);

        var ids = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            var job = new DocumentProcessingJob { DocumentId = Guid.NewGuid(), Status = "Queued", CurrentStage = "Queued", CreatedAtUtc = DateTimeOffset.UtcNow.AddSeconds(i) };
            await jobs.SaveAsync(job);
            ids.Add(job.JobId);
        }

        // Two workers (two servers) take jobs at the same time: together they get every job exactly once.
        var got = new System.Collections.Concurrent.ConcurrentBag<Guid>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        async Task Work(Bold.IDP.Infrastructure.Queues.DatabaseBackgroundJobQueue queue)
        {
            try
            {
                while (got.Count < 6)
                {
                    got.Add(await queue.DequeueAsync(cts.Token));
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        await Task.WhenAll(Work(a), Work(b));
        Assert.Equal(ids.OrderBy(x => x), got.OrderBy(x => x));

        // A worker that takes a job and dies never updates it again: once its lease is over, another worker gets the same job.
        await using (var db = await _services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>().CreateDbContextAsync())
        {
            await db.ProcessingJobs.Where(x => x.JobId == ids[0]).ExecuteUpdateAsync(set => set.SetProperty(x => EF.Property<DateTime?>(x, "ClaimedUntilUtc"), (DateTime?)DateTime.UtcNow.AddMinutes(-1)));
        }

        Assert.Equal(ids[0], await b.DequeueAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token));

        // A finished job is never handed out again.
        var done = (await jobs.GetAsync(ids[1]))!;
        done.Status = "Completed";
        await jobs.UpdateAsync(done);
        await using (var db = await _services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>().CreateDbContextAsync())
        {
            await db.ProcessingJobs.ExecuteUpdateAsync(set => set.SetProperty(x => EF.Property<DateTime?>(x, "ClaimedUntilUtc"), (DateTime?)DateTime.UtcNow.AddMinutes(-1)));
        }

        var again = new List<Guid>();
        using var shortCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            while (true) again.Add(await a.DequeueAsync(shortCts.Token));
        }
        catch (OperationCanceledException)
        {
        }

        Assert.DoesNotContain(ids[1], again);
        Assert.Contains(ids[0], again);
    }

    [PostgresFact]
    public async Task Job_Attempts_Are_Stored_And_An_Older_Copy_Cannot_Lower_Them()
    {
        var jobs = _services!.GetRequiredService<IProcessingJobRepository>();
        var job = new DocumentProcessingJob { DocumentId = Guid.NewGuid(), Status = "Processing", CurrentStage = "OCRProcessing" };
        await jobs.SaveAsync(job);

        var stale = (await jobs.GetAsync(job.JobId))!;
        var current = (await jobs.GetAsync(job.JobId))!;
        current.AttemptCount = 2;
        await jobs.UpdateAsync(current);
        stale.Progress = 50;
        await jobs.UpdateAsync(stale);

        var stored = (await jobs.GetAsync(job.JobId))!;
        Assert.Equal(2, stored.AttemptCount);
        Assert.Equal(50, stored.Progress);
    }

    [PostgresFact]
    public async Task Schema_Maintenance_Time_Survives_And_Is_Shared()
    {
        var one = Instance((c, s, st) => new DatabaseSchemaAdministrationState(c, st));
        var two = Instance((c, s, st) => new DatabaseSchemaAdministrationState(c, st));
        Assert.Null(one.LastMaintenance);
        var at = new DateTimeOffset(2026, 11, 24, 10, 30, 0, TimeSpan.Zero);
        one.LastMaintenance = at;
        Assert.Equal(at, two.LastMaintenance);
        one.LastMaintenance = at.AddHours(1);
        Assert.Equal(at.AddHours(1), two.LastMaintenance);
    }

    [PostgresFact]
    public async Task Document_Counts_And_Recent_Come_From_The_Database_And_Match_The_In_Memory_Answer()
    {
        var documents = Instance((c, s, st) => new DatabaseDocumentRepository(c, st));
        var statuses = new[] { DocumentStatus.Uploaded, DocumentStatus.Processing, DocumentStatus.ReviewRequired, DocumentStatus.ReviewRequired, DocumentStatus.Completed, DocumentStatus.Failed, DocumentStatus.Ready };
        var made = new List<DocumentContext>();
        for (var i = 0; i < statuses.Length; i++)
        {
            var document = new DocumentContext(DefaultTenant.Id, $"d{i}.pdf", "application/pdf", 10)
            {
                Status = statuses[i],
                CurrentStage = i % 2 == 0 ? ProcessingStage.ExtractionCompleted : ProcessingStage.OCRCompleted,
                UploadedAtUtc = Now.AddMinutes(i)
            };
            made.Add(document);
            await documents.UpsertAsync(document);
        }

        var fromDatabase = await documents.CountAsync();
        var inMemory = await ((BoldIdp.Domain.IDocumentRepository)new InMemoryCountsOnly(made)).CountAsync();
        Assert.Equal(inMemory.ByStatus.OrderBy(x => x.Key), fromDatabase.ByStatus.OrderBy(x => x.Key));
        Assert.Equal(inMemory.ByStage.OrderBy(x => x.Key), fromDatabase.ByStage.OrderBy(x => x.Key));
        Assert.Equal(7, fromDatabase.Total);
        Assert.Equal(2, fromDatabase.Status(DocumentStatus.ReviewRequired));

        var recent = await documents.GetRecentAsync(3);
        Assert.Equal(new[] { "d6.pdf", "d5.pdf", "d4.pdf" }, recent.Select(d => d.FileName));
        Assert.Empty(await documents.GetRecentAsync(0));
    }

    private sealed class InMemoryCountsOnly(IReadOnlyCollection<DocumentContext> all) : BoldIdp.Domain.IDocumentRepository
    {
        public Task<DocumentContext?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(all.FirstOrDefault(d => d.Id == id));
        public Task<IReadOnlyCollection<DocumentContext>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult(all);
        public Task UpsertAsync(DocumentContext document, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [PostgresFact]
    public async Task Export_List_Filters_Sorts_And_Pages_In_The_Database_Like_The_In_Memory_Version()
    {
        var jobs = Instance((c, s, st) => new DatabaseExportJobRepository(c, st));
        var made = new List<ExportJob>();
        for (var i = 0; i < 7; i++)
        {
            var job = ExportJob.CreatePending(Guid.NewGuid(), "schema", "m", "1", "d", "c" + i, "{}", "H", "t", Now.AddMinutes(i));
            if (i % 3 == 0) { job.Queue(Now.AddMinutes(i)); job.StartExecution(Now.AddMinutes(i)); job.MarkExported(Now.AddMinutes(i)); }
            made.Add(job);
            await jobs.SaveAsync(job);
        }

        var memory = new InMemoryExportJobsOnly(made);
        foreach (var (status, page, size) in new (ExportStatus?, int, int)[] { (null, 1, 3), (null, 2, 3), (null, 3, 3), (ExportStatus.Exported, 1, 10), (ExportStatus.Pending, 2, 2), (ExportStatus.Failed, 1, 5) })
        {
            var db = await jobs.QueryAsync(status, null, page, size);
            var mem = await ((IExportJobRepository)memory).QueryAsync(status, null, page, size);
            Assert.Equal(mem.Total, db.Total);
            Assert.Equal(mem.Items.Select(j => j.Id), db.Items.Select(j => j.Id));
        }

        var one = made[2].DocumentId;
        Assert.Equal(made[2].Id, Assert.Single((await jobs.QueryAsync(null, one, 1, 10)).Items).Id);
        var counts = await jobs.CountByStatusAsync();
        Assert.Equal(3, counts[ExportStatus.Exported]);
        Assert.Equal(4, counts[ExportStatus.Pending]);
    }

    private sealed class InMemoryExportJobsOnly(IReadOnlyCollection<ExportJob> all) : IExportJobRepository
    {
        public Task SaveAsync(ExportJob job, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<ExportJob?> GetAsync(Guid exportJobId, CancellationToken cancellationToken = default) => Task.FromResult(all.FirstOrDefault(j => j.Id == exportJobId));
        public Task<IReadOnlyCollection<ExportJob>> GetByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<ExportJob>>(all.Where(j => j.DocumentId == documentId).ToArray());
        public Task<IReadOnlyCollection<ExportJob>> GetByStatusAsync(ExportStatus status, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyCollection<ExportJob>>(all.Where(j => j.Status == status).ToArray());
        public Task<IReadOnlyCollection<ExportJob>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult(all);
    }

    // ---- Save -> load oracle -------------------------------------------------------------------------------------------------------
    // Build an object with EVERY property set to a distinct, non-default value, store it, load it, and compare every public property.
    // A property that is not mapped (or mapped wrongly) comes back as its default and fails here, which a green suite would not show.

    private static void AssertSameValues(object expected, object actual, string path = "")
    {
        var type = expected.GetType();
        foreach (var property in type.GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public).Where(p => p.GetIndexParameters().Length == 0 && p.CanRead))
        {
            if (property.Name is "DomainEvents" or "AuditTrail" or "ContentBytes") continue;
            var left = property.GetValue(expected);
            var right = property.GetValue(actual);
            AssertSameValue(left, right, path + type.Name + "." + property.Name);
        }
    }

    private static void AssertSameValue(object? left, object? right, string path)
    {
        if (left is null || right is null)
        {
            Assert.True(left is null && right is null, $"{path}: expected {(left ?? "null")} but loaded {(right ?? "null")}");
            return;
        }

        switch (left)
        {
            case DateTime a: Assert.True(Math.Abs((a.ToUniversalTime() - ((DateTime)right).ToUniversalTime()).TotalMilliseconds) < 1, $"{path}: {a:O} vs {right:O}"); return;
            case DateTimeOffset a: Assert.True(Math.Abs((a - (DateTimeOffset)right).TotalMilliseconds) < 1, $"{path}: {a:O} vs {right:O}"); return;
            case string or ValueType: Assert.True(Equals(left, right), $"{path}: expected '{left}' but loaded '{right}'"); return;
            case byte[] a: Assert.Equal(a, (byte[])right); return;
            case System.Collections.IDictionary a:
                var b = (System.Collections.IDictionary)right;
                Assert.True(a.Count == b.Count, $"{path}: {a.Count} entries vs {b.Count}");
                foreach (var key in a.Keys) AssertSameValue(a[key], b[key], path + "[" + key + "]");
                return;
            case System.Collections.IEnumerable a:
                var x = a.Cast<object?>().ToList(); var y = ((System.Collections.IEnumerable)right).Cast<object?>().ToList();
                Assert.True(x.Count == y.Count, $"{path}: {x.Count} items vs {y.Count}");
                for (var n = 0; n < x.Count; n++) AssertSameValue(x[n], y[n], path + "[" + n + "]");
                return;
            default:
                if (left.GetType().IsClass && !left.GetType().Namespace!.StartsWith("System")) { AssertSameValues(left, right, path + "."); return; }
                Assert.True(Equals(left, right), $"{path}: expected '{left}' but loaded '{right}'");
                return;
        }
    }

    [PostgresFact]
    public async Task Every_Property_Of_A_Processing_Job_And_A_Document_Record_Survives_Save_And_Load()
    {
        var t = new DateTimeOffset(2026, 3, 4, 5, 6, 7, 123, TimeSpan.Zero);
        var job = new BoldIdp.Domain.Processing.DocumentProcessingJob { JobId = Guid.NewGuid(), DocumentId = Guid.NewGuid(), Status = "Processing", CurrentStage = "ExtractionProcessing", Progress = 57, CreatedAtUtc = t, UpdatedAtUtc = t.AddMinutes(3) };
        var jobs = Instance((c, s, st) => new DatabaseProcessingJobRepository(c, st));
        await jobs.SaveAsync(job);
        AssertSameValues(job, (await jobs.GetAsync(job.JobId))!);
        job.Status = "Completed"; job.CurrentStage = "Completed"; job.Progress = 100; job.UpdatedAtUtc = t.AddMinutes(9);
        await jobs.UpdateAsync(job); // the update path writes every column again
        AssertSameValues(job, (await jobs.GetAsync(job.JobId))!);

        var record = new BoldIdp.Domain.Documents.Document { Id = Guid.NewGuid(), FileName = "a b.pdf", StoragePath = "2026/03/x.pdf", ContentType = "application/pdf", FileSize = 123456789012, Status = "ReviewRequired", CurrentStage = "Completed", Progress = 100, CreatedAtUtc = t, UpdatedAtUtc = t.AddMinutes(1) };
        var records = _services!.GetRequiredService<BoldIdp.Application.Abstractions.Repositories.IDocumentRepository>();
        await records.SaveAsync(record);
        AssertSameValues(record, (await records.GetAsync(record.Id))!);
        record.FileName = "renamed.pdf"; record.StoragePath = "2026/03/renamed.pdf"; record.ContentType = "image/png"; record.FileSize = 77; record.Status = "Completed"; record.CurrentStage = "Done"; record.Progress = 1; record.UpdatedAtUtc = t.AddHours(1);
        await records.UpdateAsync(record);
        AssertSameValues(record, (await records.GetAsync(record.Id))!);
    }

    [PostgresFact]
    public async Task Every_Property_Of_An_Integration_Source_And_Destination_Survives_Save_And_Load()
    {
        var t = new DateTimeOffset(2026, 3, 4, 5, 6, 7, 123, TimeSpan.Zero);
        var tenant = Guid.NewGuid();
        var sources = _services!.GetRequiredService<IIntegrationSourceRepository>();
        var source = new IntegrationSource
        {
            TenantId = tenant,
            Name = "Mail ä ü",
            SourceType = IntegrationSourceType.Email,
            Status = IntegrationConfigStatus.Active,
            AuthMethod = AuthenticationMethod.OAuth2,
            CredentialRef = CredentialReference.SecretStore,
            CredentialPath = "vault/path",
            ConfigurationJson = "{\"a\":[1,2]}",
            LastTestResult = ConnectionTestResult.Success,
            LastTestedAtUtc = t,
            LastSyncAtUtc = t.AddHours(1),
            TotalDocumentsIngested = 5_000_000_000,
            Notes = "n",
            IsEnabled = false,
            CreatedBy = "c",
            UpdatedBy = "u"
        };
        await sources.CreateAsync(source);
        var loadedSource = (await sources.GetByIdAsync(source.Id, tenant))!;
        AssertSameValues(source, loadedSource);
        loadedSource.Name = "Renamed"; loadedSource.Status = IntegrationConfigStatus.Draft; loadedSource.AuthMethod = AuthenticationMethod.ApiKey; loadedSource.CredentialRef = CredentialReference.Inline; loadedSource.CredentialPath = "q";
        loadedSource.ConfigurationJson = "{\"b\":2}"; loadedSource.LastTestResult = ConnectionTestResult.FailedConnectivity; loadedSource.TotalDocumentsIngested = 11; loadedSource.Notes = "n9"; loadedSource.IsEnabled = true; loadedSource.UpdatedBy = "u9";
        await sources.UpdateAsync(loadedSource);
        AssertSameValues(loadedSource, (await sources.GetByIdAsync(source.Id, tenant))!);

        var destinations = _services!.GetRequiredService<IIntegrationDestinationRepository>();
        var destination = new IntegrationDestination
        {
            TenantId = tenant,
            Name = "Hook",
            DestinationType = IntegrationDestinationType.RESTWebhook,
            Status = IntegrationConfigStatus.Active,
            AuthMethod = AuthenticationMethod.ApiKey,
            CredentialRef = CredentialReference.SecretStore,
            CredentialPath = "p",
            ConfigurationJson = "{}",
            DeliveryMode = DeliveryMode.OnApproval,
            LastTestResult = ConnectionTestResult.FailedAuth,
            LastTestedAtUtc = t,
            LastDeliveryAtUtc = t.AddHours(2),
            TotalDocumentsDelivered = 7_000_000_000,
            TotalDeliveryFailures = 9,
            Notes = "n2",
            IsEnabled = true,
            CreatedBy = "c2",
            UpdatedBy = "u2"
        };
        await destinations.CreateAsync(destination);
        var loadedDestination = (await destinations.GetByIdAsync(destination.Id, tenant))!;
        AssertSameValues(destination, loadedDestination);
        loadedDestination.Name = "Hook2"; loadedDestination.DestinationType = IntegrationDestinationType.SqlDatabase; loadedDestination.DeliveryMode = DeliveryMode.OnSchedule; loadedDestination.TotalDocumentsDelivered = 3; loadedDestination.TotalDeliveryFailures = 1;
        loadedDestination.LastTestResult = ConnectionTestResult.Success; loadedDestination.Notes = "n3"; loadedDestination.IsEnabled = false; loadedDestination.UpdatedBy = "u3";
        await destinations.UpdateAsync(loadedDestination);
        AssertSameValues(loadedDestination, (await destinations.GetByIdAsync(destination.Id, tenant))!);
    }

    private async Task<string> StoredConfigurationAsync(Guid destinationId)
    {
        await using var db = await _services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>().CreateDbContextAsync();
        return await db.IntegrationDestinations.Where(x => x.Id == destinationId).Select(x => x.ConfigurationJson).SingleAsync();
    }

    [PostgresFact]
    public async Task Destination_Secrets_Are_Encrypted_In_The_Database_And_Readable_Through_The_Repository()
    {
        const string Configuration = """{"host":"sftp.company.com","username":"u","secret":"Pa55-word"}""";
        var tenant = Guid.NewGuid();
        var destinations = _services!.GetRequiredService<IIntegrationDestinationRepository>();
        var destination = new IntegrationDestination { TenantId = tenant, Name = "Files", DestinationType = IntegrationDestinationType.SFTP, Status = IntegrationConfigStatus.Active, IsEnabled = true, ConfigurationJson = Configuration };

        Assert.Equal(Configuration, (await destinations.CreateAsync(destination)).ConfigurationJson);
        Assert.DoesNotContain("Pa55-word", await StoredConfigurationAsync(destination.Id));
        Assert.Contains("sftp.company.com", await StoredConfigurationAsync(destination.Id));
        Assert.Equal(Configuration, (await destinations.GetAllByTenantAsync(tenant)).Single().ConfigurationJson);
        Assert.Equal(Configuration, (await destinations.GetActiveAsync(tenant)).Single().ConfigurationJson);
        Assert.Equal(Configuration, (await destinations.GetByTypeAsync(tenant, IntegrationDestinationType.SFTP)).Single().ConfigurationJson);

        var loaded = (await destinations.GetByIdAsync(destination.Id, tenant))!;
        loaded.ConfigurationJson = Configuration.Replace("Pa55-word", "Changed-1");
        Assert.Contains("Changed-1", (await destinations.UpdateAsync(loaded)).ConfigurationJson);
        Assert.DoesNotContain("Changed-1", await StoredConfigurationAsync(destination.Id));

        // Only the configuration that was read may be replaced, although the stored text is different every time.
        var current = (await destinations.GetByIdAsync(destination.Id, tenant))!.ConfigurationJson;
        Assert.False(await destinations.TryReplaceConfigurationAsync(destination.Id, tenant, Configuration, "{}"));
        Assert.True(await destinations.TryReplaceConfigurationAsync(destination.Id, tenant, current, current.Replace("Changed-1", "Changed-2")));
        Assert.DoesNotContain("Changed-2", await StoredConfigurationAsync(destination.Id));
        Assert.Contains("Changed-2", (await destinations.GetByIdAsync(destination.Id, tenant))!.ConfigurationJson);
    }

    [PostgresFact]
    public async Task Destination_Secrets_Saved_In_Plain_Text_By_An_Earlier_Version_Are_Encrypted_Once()
    {
        const string Configuration = """{"url":"https://erp.company.com","authType":"None","headers":{"X-Api-Key":"old-key-1"}}""";
        var destination = new IntegrationDestination { Id = Guid.NewGuid(), TenantId = Guid.NewGuid(), Name = "Old", DestinationType = IntegrationDestinationType.RESTWebhook, ConfigurationJson = Configuration, Version = 4 };
        await using (var db = await _services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>().CreateDbContextAsync())
        {
            db.IntegrationDestinations.Add(destination);
            await db.SaveChangesAsync();
        }

        var destinations = (DatabaseIntegrationDestinationRepository)_services!.GetRequiredService<IIntegrationDestinationRepository>();
        Assert.Equal(Configuration, (await destinations.GetByIdAsync(destination.Id, destination.TenantId))!.ConfigurationJson);

        Assert.Equal(1, await destinations.EncryptSavedSecretsAsync());
        var stored = await StoredConfigurationAsync(destination.Id);
        Assert.DoesNotContain("old-key-1", stored);
        Assert.Equal(0, await destinations.EncryptSavedSecretsAsync());
        Assert.Equal(stored, await StoredConfigurationAsync(destination.Id));

        var loaded = (await destinations.GetByIdAsync(destination.Id, destination.TenantId))!;
        Assert.Equal(Configuration, loaded.ConfigurationJson);
        Assert.Equal(4, loaded.Version);
    }

    [PostgresFact]
    public async Task Every_Property_Of_An_Export_Job_Delivery_Record_Attempt_And_Event_Survives_Save_And_Load()
    {
        var t = new DateTimeOffset(2026, 3, 4, 5, 6, 7, 123, TimeSpan.Zero);
        var jobs = Instance((c, s, st) => new DatabaseExportJobRepository(c, st));
        var job = BoldIdp.Domain.Exports.ExportJob.CreatePending(Guid.NewGuid(), "schema", "map", "2", "dest", "corr-9", "{\"x\":1}", "HASH9", "me", t);
        // Save at every step of the job's life, as the application does: the first save inserts, every later save updates.
        await jobs.SaveAsync(job);
        AssertSameValues(job, (await jobs.GetAsync(job.Id))!);
        job.Queue(t); await jobs.SaveAsync(job);
        AssertSameValues(job, (await jobs.GetAsync(job.Id))!);
        job.StartExecution(t.AddMinutes(1)); await jobs.SaveAsync(job);
        AssertSameValues(job, (await jobs.GetAsync(job.Id))!);
        job.MarkFailed(t.AddMinutes(2), "bad gateway"); await jobs.SaveAsync(job);
        var failed = (await jobs.GetAsync(job.Id))!;
        AssertSameValues(job, failed);
        Assert.Equal("bad gateway", failed.FailureReason);
        Assert.Equal(1, failed.Attempts);

        // Delivery record: inserted while running, then updated when it finishes.
        var records = Instance((c, s, st) => new DatabaseDeliveryRecordRepository(c, st));
        var record = new BoldIdp.Domain.Exports.DeliveryRecord(job.Id, "dest", 1, "corr-9", t);
        await records.SaveAsync(record);
        AssertSameValues(record, (await records.GetByExportJobAsync(job.Id)).Single());
        record.Fail(t.AddSeconds(5), "E42", "boom", true);
        await records.SaveAsync(record);
        var failedRecord = (await records.GetByExportJobAsync(job.Id)).Single();
        AssertSameValues(record, failedRecord);
        Assert.Equal("E42", failedRecord.FailureCode);

        var attempts = Instance((c, s, st) => new DatabaseDeliveryAttemptRepository(c, st));
        var attempt = new BoldIdp.Domain.Exports.DeliveryAttempt(Guid.NewGuid(), job.Id, record.Id, 1, "corr-9", t, t.AddSeconds(5), TimeSpan.FromMilliseconds(5123), "req", "resp", "502", "Failed", "bad gateway");
        await attempts.AddAsync(attempt);
        Assert.Equal(attempt, (await attempts.GetByExportJobAsync(job.Id)).Single());

        var events = Instance((c, s, st) => new DatabaseExportEventRepository(c, st));
        var ev = new BoldIdp.Domain.Exports.ExportEvent(Guid.NewGuid(), job.Id, "ExportFailed", "corr-9", t, "detail");
        await events.AddAsync(ev);
        Assert.Equal(ev, (await events.GetByExportJobAsync(job.Id)).Single());
    }

    [PostgresFact]
    public async Task Every_Property_Of_An_Audit_Entry_And_An_Email_Run_Survives_Save_And_Load()
    {
        var audit = _services!.GetRequiredService<IReviewAuditRepository>();
        var entry = new ReviewAudit(Guid.NewGuid(), Guid.NewGuid(), Tenant, "FieldModified", UserA, new DateTime(2026, 3, 4, 5, 6, 7, 123, DateTimeKind.Utc), new Dictionary<string, string> { ["before"] = "A ä", ["after"] = "B" })
        { FieldId = Guid.NewGuid(), Signature = "c2ln", SignatureKeyId = "k1" };
        var stored = await audit.StoreAuditAsync(entry);
        var loaded = (await audit.GetAuditHistoryAsync(Tenant, entry.ReviewId)).Single();
        Assert.Equal(stored.Sequence, loaded.Sequence);
        AssertSameValues(entry with { Sequence = stored.Sequence }, loaded);

        var t = new DateTimeOffset(2026, 3, 4, 5, 6, 7, 123, TimeSpan.Zero);
        var runs = Instance((c, s, st) => new DatabaseEmailIntakeRunStore(c, st));
        var run = new IntegrationSyncJob
        {
            TenantId = Guid.NewGuid(),
            IntegrationSourceId = Guid.NewGuid(),
            SyncTrigger = "Schedule",
            Status = "Completed",
            CreatedAtUtc = t,
            StartedAtUtc = t.AddSeconds(1),
            CompletedAtUtc = t.AddSeconds(9),
            DocumentsProcessed = 5,
            DocumentsSucceeded = 3,
            DocumentsFailed = 1,
            DocumentsSkipped = 1,
            ErrorMessage = "e",
            ErrorStackTrace = "st",
            MetadataJson = "{\"m\":1}",
            ItemResultsJson = "[1]",
            Version = 4
        };
        await runs.SaveRunAsync(run);
        AssertSameValues(run, (await runs.GetRunsAsync(run.IntegrationSourceId, 5)).Single());
    }

    [PostgresFact]
    public async Task Every_Property_Of_An_Extraction_And_Its_Fields_Survives_Save_And_Load()
    {
        var extractions = _services!.GetRequiredService<BoldIdp.Domain.IDocumentExtractionRepository>();
        var t = new DateTimeOffset(2026, 3, 4, 5, 6, 7, 123, TimeSpan.Zero);
        var id = Guid.NewGuid();
        var extraction = new BoldIdp.Domain.DocumentExtraction(Guid.NewGuid(), "Invoice", "engine", "9.1", 0.8125m, t,
            new[]
            {
                new BoldIdp.Domain.DocumentExtractionField { FieldName = "Total", FieldValue = "12.50", Confidence = 0.91m, PageNumber = 2, Source = "OCR", ValidationStatus = "NeedsReview", LocationMetadata = "{\"x\":1}", ConfidenceSource = "model", CreatedAtUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc) },
                new BoldIdp.Domain.DocumentExtractionField { FieldName = "Vendor", FieldValue = "ACME ä", Confidence = 0.5m, Source = "OCR", ValidationStatus = "Validated", CreatedAtUtc = new DateTime(2026, 1, 2, 3, 4, 6, DateTimeKind.Utc) }
            }, "native", "raw payload")
        { Id = id, ResultMetadata = BoldIdp.Domain.ExtractionResultMetadata.Fallback(BoldIdp.Domain.ExtractionSource.DataExtractor, "why", "ErrType", "stk-1") };
        await extractions.CreateExtractionAsync(extraction);
        var loaded = (await extractions.GetExtractionAsync(id))!;
        loaded.Fields = loaded.Fields.OrderBy(f => f.FieldName).ToList();
        extraction.Fields = extraction.Fields.OrderBy(f => f.FieldName).ToList();
        AssertSameValues(extraction, loaded);

        // Update: change a field value, remove the other: the stored list follows.
        loaded.Fields = loaded.Fields.Where(f => f.FieldName == "Total").ToList();
        loaded.Fields[0].FieldValue = "99.00";
        await extractions.UpdateExtractionAsync(loaded);
        var after = (await extractions.GetExtractionAsync(id))!;
        Assert.Equal("99.00", Assert.Single(after.Fields).FieldValue);
    }

    // Work item 0001: a table returns its rows in no fixed order (in PostgreSQL a changed row moves), and the order decides the row of a line item.
    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_Fields_Of_An_Extraction_Come_Back_In_Their_Order_Also_When_Stored_Before_The_Order_Was_Recorded(bool recorded)
    {
        var extractions = _services!.GetRequiredService<BoldIdp.Domain.IDocumentExtractionRepository>();
        var extraction = new BoldIdp.Domain.DocumentExtraction(Guid.NewGuid(), "Invoice", "e", "1", 90m, DateTimeOffset.UtcNow, Enumerable.Range(1, 6).Select(i => new BoldIdp.Domain.DocumentExtractionField
        {
            FieldName = "Amount",
            FieldValue = $"{i}",
            PageNumber = 1 + (i / 4),
            LocationMetadata = $$"""{"PageNumber":1,"X":5,"Y":{{(i / 4 * -200) + (i * 20)}}}"""
        }).ToList());
        await extractions.CreateExtractionAsync(extraction);
        await using var db = _services!.GetRequiredService<IDbContextFactory<BoldIdpDbContext>>().CreateDbContext();
        if (!recorded) await db.Database.ExecuteSqlRawAsync("UPDATE bold_document_extraction_fields SET field_order = NULL");

        // Changing the first two moves them behind the others in the table, and must not make up an order that was never recorded.
        foreach (var field in extraction.Fields.Take(2)) await extractions.UpdateValidationStatusAsync(extraction.Id, field.Id, "Validated");

        Assert.Equal(["1", "2", "3", "4", "5", "6"], (await extractions.GetExtractionAsync(extraction.Id))!.Fields.Select(f => f.FieldValue));
        Assert.Equal(["1", "2", "3", "4", "5", "6"], (await extractions.GetByDocumentIdAsync(extraction.DocumentId))!.Fields.Select(f => f.FieldValue));
        Assert.Equal(recorded ? 6 : 0, await db.DocumentExtractions.SelectMany(e => e.Fields).CountAsync(f => f.Position != null));
    }

    [PostgresFact]
    public async Task Every_Property_Of_A_Review_Survives_Save_Draft_Approve_And_Load()
    {
        var reviews = _services!.GetRequiredService<IReviewRepository>();
        var review = InReview();
        await reviews.SaveAsync(review);

        var loaded = (await reviews.GetAsync(review.TenantId, review.Id))!;
        var changes = ResolveAll(loaded);
        loaded.SaveDraft(UserA, changes.Take(1), "draft notes", LockDuration, Now.AddMinutes(1));
        Assert.True(await reviews.UpdateAsync(loaded));

        var afterDraft = (await reviews.GetAsync(review.TenantId, review.Id))!;
        AssertSameValues(loaded, afterDraft);
        Assert.NotNull(afterDraft.DraftData);
        Assert.Equal("draft notes", afterDraft.DraftData!.Notes);
        Assert.NotNull(afterDraft.Lock);

        afterDraft.Approve(UserA, ResolveAll(afterDraft), "approved ok", Array.Empty<string>(), Now.AddMinutes(2));
        Assert.True(await reviews.UpdateAsync(afterDraft));
        var approved = (await reviews.GetAsync(review.TenantId, review.Id))!;
        AssertSameValues(afterDraft, approved);
        Assert.Equal(ReviewStatus.Approved, approved.ReviewStatus);
        Assert.NotNull(approved.ApprovedData);
        Assert.Equal(afterDraft.RowVersion, approved.RowVersion);
    }

    [PostgresFact]
    public async Task Every_Property_Of_A_Document_Survives_Save_And_Load_And_Counts_Match()
    {
        var documents = Instance((c, s, st) => new DatabaseDocumentRepository(c, st));
        var t = new DateTimeOffset(2026, 3, 4, 5, 6, 7, 123, TimeSpan.Zero);
        var document = new DocumentContext(DefaultTenant.Id, "orig ä.pdf", "application/pdf", 4321, "mail", "invoice", "creator", "shown.pdf", 3, ProcessingStage.ExtractionCompleted)
        {
            UserId = Guid.NewGuid(),
            StoragePath = "2026/03/k.pdf",
            FileHash = "abc123",
            CorrelationId = "corr-1",
            Status = DocumentStatus.ReviewRequired,
            Progress = 75,
            UploadedAtUtc = t,
            UpdatedAtUtc = t.AddMinutes(4),
            DocumentType = "Invoice",
            ClassificationConfidence = 0.875m,
            ClassificationSource = "Rules",
            ClassificationTimestamp = t.AddSeconds(30),
            MatchedSchema = "pkg-1",
            SchemaName = "Invoice Processing",
            SchemaVersion = "1.2",
            SchemaSource = "System",
            ReviewComments = "rc",
            RejectionReason = "rr",
            ReviewStartedAtUtc = t.AddMinutes(1),
            ReviewSavedAtUtc = t.AddMinutes(2),
            ReviewCompletedAtUtc = t.AddMinutes(3),
            OcrResult = new BoldIdp.Domain.OcrResult { DocumentId = Guid.NewGuid(), ProviderName = "ocr", RawText = "text ä", ConfidenceScore = 0.7m, ProcessedAtUtc = t },
            ReviewAssignment = new BoldIdp.Domain.DocumentReviewAssignment { DocumentId = Guid.NewGuid(), AssignedUserId = "u1", AssignedDate = t, ReviewStatus = BoldIdp.Domain.ReviewStatus.Saved, DueDate = t.AddDays(2), Priority = 3 },
            ReviewFields = new List<BoldIdp.Domain.ReviewField> { new() { FieldName = "Total", OriginalValue = "1", CurrentValue = "2", Confidence = 0.4m, IsModified = true, ValidationStatus = "Modified", ValidationMessage = "m" } }
        };
        document.ClassificationResult = new BoldIdp.Domain.ClassificationResult { DocumentId = document.Id, DocumentType = "Invoice", ConfidenceScore = 0.9m, ClassificationModel = "m", ClassificationVersion = "v", ClassificationStatus = "Completed", ClassifiedAtUtc = t, AllowOverride = true, CandidateClasses = new[] { "A", "B" }, ClassificationConfidence = 0.9m, MatchedSchema = "pkg-1", ClassificationTimestamp = t, ClassificationSource = BoldIdp.Domain.ClassificationSource.Engine };
        document.ExtractionResult = new BoldIdp.Domain.ExtractionResult { DocumentId = document.Id, ProviderName = "ex", OverallConfidence = 0.8m, RawJson = "{}", ProcessedAtUtc = t };
        document.AddAudit("Custom", "actor", "corr-1", new Dictionary<string, string> { ["k"] = "v" }, t);

        await documents.UpsertAsync(document);
        var loaded = (await documents.GetByIdAsync(document.Id))!;
        document.UpdatedAtUtc = loaded.UpdatedAtUtc; // the store stamps the save time
        AssertSameValues(document, loaded);
        Assert.Equal(document.AuditTrail.Count, loaded.AuditTrail.Count);
        Assert.Equal("Custom", loaded.AuditTrail.Last().Action);
        Assert.Equal("v", loaded.AuditTrail.Last().Metadata["k"]);
        Assert.Empty(loaded.ContentBytes);

        // A second save writes every changed value again: scalars, results and nested lists.
        loaded.Status = DocumentStatus.Completed;
        loaded.CurrentStage = ProcessingStage.Completed;
        loaded.DisplayFileName = "other.pdf"; loaded.FileHash = "zzz"; loaded.Progress = 100; loaded.SourceSystem = "api"; loaded.DocumentType = "Receipt"; loaded.ClassificationConfidence = 0.5m;
        loaded.SchemaName = "Receipts"; loaded.ReviewComments = "rc2"; loaded.ReviewCompletedAtUtc = t.AddHours(2);
        loaded.ReviewFields[0].CurrentValue = "changed";
        loaded.OcrResult!.RawText = "new text";
        loaded.ClassificationResult!.ConfidenceScore = 0.1m;
        loaded.ReviewAssignment!.Priority = 9;
        loaded.AddAudit("Second", "actor2");
        await documents.UpsertAsync(loaded);
        var again = (await documents.GetByIdAsync(document.Id))!;
        loaded.UpdatedAtUtc = again.UpdatedAtUtc;
        AssertSameValues(loaded, again);
        Assert.Equal(DocumentStatus.Completed, again.Status);
        Assert.Equal("changed", again.ReviewFields[0].CurrentValue);
        Assert.Equal("new text", again.OcrResult!.RawText);
        Assert.Equal(9, again.ReviewAssignment!.Priority);
        Assert.Equal(loaded.AuditTrail.Count, again.AuditTrail.Count);
        Assert.Equal("Second", again.AuditTrail.Last().Action);
        Assert.Equal(1, (await documents.CountAsync()).Status(DocumentStatus.Completed));
    }

    [PostgresFact]
    public async Task A_Review_Can_Be_Locked_Unlocked_And_Locked_Again_Through_Updates()
    {
        var reviews = _services!.GetRequiredService<IReviewRepository>();
        var review = NewReview(); // never locked: the stored lock is empty
        await reviews.SaveAsync(review);

        // Unlocked -> locked: the stored review has no lock yet, the caller's copy has one.
        var loaded = (await reviews.GetAsync(review.TenantId, review.Id))!;
        Assert.Null(loaded.Lock);
        loaded.AcquireLock(UserA, LockDuration, Now);
        Assert.True(await reviews.UpdateAsync(loaded));
        var locked = (await reviews.GetAsync(review.TenantId, review.Id))!;
        Assert.NotNull(locked.Lock);
        Assert.Equal(UserA, locked.Lock!.LockedBy);
        Assert.Equal(loaded.Lock!.ExpiresAt, locked.Lock.ExpiresAt, TimeSpan.FromMilliseconds(1));

        // Locked -> renewed: the stored lock exists and changes.
        locked.AcquireLock(UserA, LockDuration, Now.AddMinutes(5));
        Assert.True(await reviews.UpdateAsync(locked));
        var renewed = (await reviews.GetAsync(review.TenantId, review.Id))!;
        Assert.Equal(locked.Lock!.ExpiresAt, renewed.Lock!.ExpiresAt, TimeSpan.FromMilliseconds(1));

        // Locked -> unlocked: the caller's copy has no lock, the stored one does.
        renewed.ReleaseLock(UserA, false, Now.AddMinutes(6));
        Assert.True(await reviews.UpdateAsync(renewed));
        Assert.Null((await reviews.GetAsync(review.TenantId, review.Id))!.Lock);

        // And locked again after being unlocked.
        var again = (await reviews.GetAsync(review.TenantId, review.Id))!;
        again.AcquireLock(UserA, LockDuration, Now.AddMinutes(7));
        Assert.True(await reviews.UpdateAsync(again));
        Assert.Equal(again.Lock!.ExpiresAt, (await reviews.GetAsync(review.TenantId, review.Id))!.Lock!.ExpiresAt, TimeSpan.FromMilliseconds(1));
    }

}

internal sealed class BoldIdpDbContextFactoryForTests : IDbContextFactory<BoldIdpDbContext>
{
    private readonly IDbContextFactory<PostgreSqlBoldIdpDbContext> _inner;
    public BoldIdpDbContextFactoryForTests(IDbContextFactory<PostgreSqlBoldIdpDbContext> inner) => _inner = inner;
    public BoldIdpDbContext CreateDbContext() => _inner.CreateDbContext();
}
