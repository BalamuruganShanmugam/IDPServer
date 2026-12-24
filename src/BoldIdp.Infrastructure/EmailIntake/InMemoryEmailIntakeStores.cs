using System.Collections.Concurrent;
using BoldIdp.Application.EmailIntake;
using BoldIdp.Domain.EmailIntake;

namespace BoldIdp.Infrastructure.EmailIntake;

public sealed class InMemoryEmailSourceRepository : IEmailSourceRepository
{
    private readonly ConcurrentDictionary<Guid, EmailSource> _sources = new();

    public Task SaveAsync(EmailSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        _sources[source.Id] = source;
        return Task.CompletedTask;
    }

    public Task<EmailSource?> GetAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_sources.TryGetValue(sourceId, out var s) && s.TenantId == tenantId ? s : null);

    public Task<IReadOnlyList<EmailSource>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<EmailSource>>(_sources.Values.Where(s => s.TenantId == tenantId).OrderBy(s => s.CreatedOn).ToArray());

    public Task<IReadOnlyList<EmailSource>> ListAllAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<EmailSource>>(_sources.Values.OrderBy(s => s.CreatedOn).ToArray());

    public Task<bool> DeleteAsync(Guid tenantId, Guid sourceId, CancellationToken cancellationToken = default)
    {
        if (_sources.TryGetValue(sourceId, out var s) && s.TenantId == tenantId)
        {
            return Task.FromResult(_sources.TryRemove(sourceId, out _));
        }

        return Task.FromResult(false);
    }
}

public sealed class InMemoryEmailActivityRepository : IEmailActivityRepository
{
    private const int MaxEntries = 5000;
    private readonly ConcurrentQueue<(long Sequence, EmailActivity Activity)> _items = new();
    private long _sequence;

    public Task AddAsync(EmailActivity activity, CancellationToken cancellationToken = default)
    {
        _items.Enqueue((Interlocked.Increment(ref _sequence), activity));
        while (_items.Count > MaxEntries && _items.TryDequeue(out _))
        {
        }

        return Task.CompletedTask;
    }

    /// <summary>Newest first; entries with the same timestamp keep reverse insertion order.</summary>
    public Task<(IReadOnlyList<EmailActivity> Items, int Total)> ListAsync(Guid tenantId, Guid? sourceId, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var matching = _items.Where(e => e.Activity.TenantId == tenantId && (sourceId is null || e.Activity.SourceId == sourceId))
            .OrderByDescending(e => e.Activity.OccurredOn)
            .ThenByDescending(e => e.Sequence)
            .Select(e => e.Activity)
            .ToArray();
        IReadOnlyList<EmailActivity> items = matching.Skip((page - 1) * pageSize).Take(pageSize).ToArray();
        return Task.FromResult((items, matching.Length));
    }
}

/// <summary>Connections kept in memory (Database:Provider = InMemory). A restart signs every source out.</summary>
public sealed class InMemoryMailboxConnectionStore : IMailboxConnectionStore
{
    private readonly ConcurrentDictionary<Guid, MailboxConnection> _connections = new();

    public Task SaveAsync(MailboxConnection connection, CancellationToken cancellationToken = default)
    {
        _connections[connection.Id] = connection;
        return Task.CompletedTask;
    }

    public Task<MailboxConnection?> GetAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_connections.TryGetValue(connectionId, out var c) && c.TenantId == tenantId ? c : null);

    public Task<IReadOnlyList<MailboxConnection>> ListAllAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<MailboxConnection>>(_connections.Values.ToArray());

    public Task DeleteAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken = default)
    {
        if (_connections.TryGetValue(connectionId, out var c) && c.TenantId == tenantId)
        {
            _connections.TryRemove(connectionId, out _);
        }

        return Task.CompletedTask;
    }
}

/// <summary>Pending popup sign-ins and their results, kept 10 minutes. Single server instance.</summary>
public sealed class InMemoryOAuthStateStore : IOAuthStateStore
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, OAuthPendingSignIn> _pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (Guid TenantId, OAuthSignInResult Result, DateTimeOffset At)> _results = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;

    public InMemoryOAuthStateStore(TimeProvider clock) => _clock = clock;

    public void Add(OAuthPendingSignIn pending)
    {
        Sweep();
        _pending[pending.State] = pending;
    }

    public OAuthPendingSignIn? Take(string state) =>
        _pending.TryRemove(state, out var pending) && pending.CreatedOn + Lifetime > _clock.GetUtcNow() ? pending : null;

    public void Complete(string state, Guid tenantId, OAuthSignInResult result) => _results[state] = (tenantId, result, _clock.GetUtcNow());

    public OAuthSignInResult? GetResult(Guid tenantId, string state)
    {
        if (_results.TryGetValue(state, out var done) && done.TenantId == tenantId)
        {
            return done.Result;
        }

        return _pending.TryGetValue(state, out var pending) && pending.TenantId == tenantId && pending.CreatedOn + Lifetime > _clock.GetUtcNow()
            ? OAuthSignInResult.Pending
            : null;
    }

    private void Sweep()
    {
        var cutoff = _clock.GetUtcNow() - Lifetime;
        foreach (var item in _pending.Where(p => p.Value.CreatedOn < cutoff).ToArray()) _pending.TryRemove(item.Key, out _);
        foreach (var item in _results.Where(r => r.Value.At < cutoff).ToArray()) _results.TryRemove(item.Key, out _);
    }
}

public sealed class InMemoryEmailSourceLock : IEmailSourceLock
{
    private readonly ConcurrentDictionary<Guid, byte> _held = new();

    public IDisposable? TryAcquire(Guid sourceId) => _held.TryAdd(sourceId, 0) ? new Release(_held, sourceId) : null;

    private sealed class Release : IDisposable
    {
        private readonly ConcurrentDictionary<Guid, byte> _held;
        private readonly Guid _id;
        private int _disposed;

        public Release(ConcurrentDictionary<Guid, byte> held, Guid id)
        {
            _held = held;
            _id = id;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _held.TryRemove(_id, out _);
            }
        }
    }
}

public sealed class InMemoryEmailIntakeState : IEmailIntakeState
{
    private readonly ConcurrentDictionary<(Guid, string), int> _failures = new();
    private readonly ConcurrentDictionary<(Guid, string, int), byte> _imported = new();
    private readonly ConcurrentDictionary<(Guid, string), byte> _skipped = new();

    public int RecordFailure(Guid sourceId, string messageId) => _failures.AddOrUpdate((sourceId, messageId), 1, (_, n) => n + 1);

    public bool IsAttachmentImported(Guid sourceId, string messageId, int attachmentIndex) => _imported.ContainsKey((sourceId, messageId, attachmentIndex));

    public void MarkAttachmentImported(Guid sourceId, string messageId, int attachmentIndex) => _imported[(sourceId, messageId, attachmentIndex)] = 0;

    public bool TryMarkSkipped(Guid sourceId, string messageId) => _skipped.TryAdd((sourceId, messageId), 0);

    public void Forget(Guid sourceId, string messageId)
    {
        _failures.TryRemove((sourceId, messageId), out _);
        _skipped.TryRemove((sourceId, messageId), out _);
        foreach (var key in _imported.Keys.Where(k => k.Item1 == sourceId && k.Item2 == messageId).ToArray())
        {
            _imported.TryRemove(key, out _);
        }
    }
}
