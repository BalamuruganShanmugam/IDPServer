using BoldIdp.Domain.ApiIntake;

namespace BoldIdp.Application.ApiIntake;

/// <summary>Configuration section "ApiIntake" (section 8 of the S-009E spec).</summary>
public sealed class ApiIntakeOptions
{
    public const string SectionName = "ApiIntake";

    /// <summary>Public address callers use, for example "https://idp.company.com". Empty: the client uses its own origin.</summary>
    public string PublicBaseUrl { get; set; } = string.Empty;

    public int MaxPagesPerDocument { get; set; } = 500;

    /// <summary>Addresses or CIDR ranges of reverse proxies whose X-Forwarded-For header is trusted (for example the nginx container network).</summary>
    public List<string> TrustedProxies { get; set; } = new();

    public ApiRateLimitOptions RateLimits { get; set; } = new();

    public ApiQuotaOptions Quota { get; set; } = new();

    /// <summary>Folder for the Data Protection key ring that encrypts HMAC secrets. Empty: the default key ring of the host.</summary>
    public string DataProtectionKeysPath { get; set; } = string.Empty;

    public int EffectiveMaxPages => Math.Clamp(MaxPagesPerDocument, ApiIntakeRules.MinPagesPerDocument, ApiIntakeRules.MaxPagesPerDocumentCeiling);
}

public sealed class ApiRateLimitOptions
{
    public int PerSourcePerMinute { get; set; } = 60;
    public int PerSourcePerDay { get; set; } = 10_000;
    public int PerTenantPerMinute { get; set; } = 300;
    public int FailedAuthThreshold { get; set; } = 20;
    public int FailedAuthWindowMinutes { get; set; } = 5;
    public int BlockMinutes { get; set; } = 15;
}

public sealed class ApiQuotaOptions
{
    /// <summary>Pages per calendar month (UTC) received through REST API sources. 0 = unlimited.</summary>
    public int MonthlyPageLimit { get; set; }

    public bool AllowOverage { get; set; }
}

public interface IApiSourceRepository
{
    Task SaveAsync(ApiSource source, CancellationToken cancellationToken = default);

    Task<ApiSource?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default);

    /// <summary>Inbound lookup. The public id is all a caller sends, so this lookup is not tenant-filtered.</summary>
    Task<ApiSource?> FindByPublicIdAsync(string publicId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ApiSource>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default);
}

/// <summary>One inbound request as shown in the Activity tab. ResultCode is "Accepted", "IdempotentReplay" or an error code.</summary>
public sealed record ApiRequestRecord(
    Guid Id,
    Guid TenantId,
    Guid SourceId,
    DateTimeOffset OccurredOn,
    string ResultCode,
    int HttpStatus,
    string? FileName,
    string? ExternalReference,
    Guid? DocumentId,
    int Pages,
    string CallerIp);

/// <summary>LastReceivedOn = time of the newest "Accepted" record. Kept in the log, so inbound requests never write the source itself.</summary>
public sealed record ApiSourceCounts(int Accepted24h, int Rejected24h, int Accepted7d, DateTimeOffset? LastReceivedOn);

public interface IApiRequestLog
{
    /// <summary>Adds the record and deletes this source's records older than 90 days.</summary>
    Task AddAsync(ApiRequestRecord record, CancellationToken cancellationToken = default);

    /// <summary>Newest first, at most <paramref name="limit"/> (clamped to 1..100).</summary>
    Task<IReadOnlyList<ApiRequestRecord>> ListAsync(Guid sourceId, int limit, CancellationToken cancellationToken = default);

    /// <summary>Accepted = ResultCode "Accepted". Rejected = HttpStatus ≥ 400.</summary>
    Task<ApiSourceCounts> CountAsync(Guid sourceId, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<ApiRequestRecord?> FindAcceptedAsync(Guid sourceId, Guid documentId, CancellationToken cancellationToken = default);

    Task<ApiRequestRecord?> LastRejectedAsync(Guid sourceId, CancellationToken cancellationToken = default);

    /// <summary>Sum of Pages of "Accepted" records of the tenant with OccurredOn ≥ <paramref name="fromInclusive"/>.</summary>
    Task<int> SumAcceptedPagesAsync(Guid tenantId, DateTimeOffset fromInclusive, CancellationToken cancellationToken = default);
}

/// <summary>FR-11. ResponseJson is the exact 202 body returned the first time.</summary>
public sealed record ApiIdempotencyEntry(Guid SourceId, string Key, string FileSha256, Guid DocumentId, string ResponseJson, DateTimeOffset CreatedOn);

public interface IApiIdempotencyStore
{
    /// <summary>Entries older than 7 days are treated as absent.</summary>
    Task<ApiIdempotencyEntry?> GetAsync(Guid sourceId, string key, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>False when the (source, key) pair already exists. Also deletes this source's entries older than 7 days.</summary>
    Task<bool> TryAddAsync(ApiIdempotencyEntry entry, CancellationToken cancellationToken = default);
}

/// <summary>Encrypts HMAC secrets at rest (SR-02). Implemented with ASP.NET Core Data Protection.</summary>
public interface IApiSecretProtector
{
    string Protect(string secret);

    string Unprotect(string protectedSecret);
}

public enum PageCountStatus
{
    Ok = 0,
    Unreadable = 1
}

public sealed record PageCountResult(PageCountStatus Status, int Pages);

/// <summary>FR-16. JPG and PNG are one page. PDF pages are counted; corrupt, empty or password-protected PDFs are Unreadable.</summary>
public interface IPageCounter
{
    PageCountResult Count(InboundFileKind kind, byte[] content);
}
