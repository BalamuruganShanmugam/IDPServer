using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BoldIdp.Application.Documents;
using BoldIdp.Application.Identity;
using BoldIdp.Contracts.Documents;
using BoldIdp.Domain.ApiIntake;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BoldIdp.Application.ApiIntake;

public sealed record InboundFile(string FileName, byte[] Content);

/// <summary>Everything InboundController read from the HTTP request. Header values are null when the header is absent or empty.</summary>
public sealed record InboundUploadRequest(
    string PublicId,
    IPAddress? CallerIp,
    string? ApiKey,
    string? Timestamp,
    string? Signature,
    string? IdempotencyKey,
    byte[] Body,
    bool IsMultipart,
    IReadOnlyList<InboundFile> Files,
    string? ExternalReference);

public sealed record InboundStatusRequest(string PublicId, IPAddress? CallerIp, string? ApiKey, Guid DocumentId);

public sealed record InboundAcceptedDto(Guid DocumentId, string Status, string? ExternalReference, DateTimeOffset ReceivedAt, string StatusUrl);

/// <summary>One item in a multi-file response. Mirrors <see cref="InboundAcceptedDto"/>.</summary>
public sealed record InboundAcceptedItemDto(Guid DocumentId, string Status, string? ExternalReference, string? OriginalFileName, DateTimeOffset ReceivedAt, string StatusUrl);

/// <summary>Response body when more than one file was sent in the request.</summary>
public sealed record InboundAcceptedBatchDto(string Status, string? ExternalReference, DateTimeOffset ReceivedAt, IReadOnlyList<InboundAcceptedItemDto> Items);

public sealed record InboundFailureDto(string Code, string Message);

public sealed record InboundStatusDto(
    Guid DocumentId,
    string Status,
    string Stage,
    string? ExternalReference,
    DateTimeOffset ReceivedAt,
    DateTimeOffset? CompletedAt,
    object? Fields,
    InboundFailureDto? Failure);

/// <summary>HTTP-free result. Errors carry Code and Detail; success carries RawJson (the exact body to write).</summary>
public sealed record InboundResult(int StatusCode, string? Code, string? Detail, string? RawJson, int? RetryAfterSeconds, string? Location, bool Replay)
{
    public static InboundResult Error(int statusCode, string code, string detail, int? retryAfterSeconds = null) =>
        new(statusCode, code, detail, null, retryAfterSeconds, null, false);
}

public static class InboundErrorCodes
{
    public const string FileMissing = "FileMissing";
    public const string InvalidField = "InvalidField";
    public const string ApiKeyMissing = "ApiKeyMissing";
    public const string ApiKeyInvalid = "ApiKeyInvalid";
    public const string SignatureMissing = "SignatureMissing";
    public const string SignatureExpired = "SignatureExpired";
    public const string SignatureInvalid = "SignatureInvalid";
    public const string IpNotAllowed = "IpNotAllowed";
    public const string SourceDisabled = "SourceDisabled";
    public const string QuotaExceeded = "QuotaExceeded";
    public const string DocumentNotFound = "DocumentNotFound";
    public const string IdempotencyConflict = "IdempotencyConflict";
    public const string FileTooLarge = "FileTooLarge";
    public const string UnsupportedFileType = "UnsupportedFileType";
    public const string FileUnreadable = "FileUnreadable";
    public const string PageLimitExceeded = "PageLimitExceeded";
    public const string RateLimited = "RateLimited";
    public const string ServiceUnavailable = "ServiceUnavailable";
    public const string Accepted = "Accepted";
    public const string IdempotentReplay = "IdempotentReplay";
}

/// <summary>S-009E inbound pipeline. The order of checks is fixed by section 3 of the spec.</summary>
public sealed class InboundUploadService
{
    private const string NotAuthenticated = "The request could not be authenticated.";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IApiSourceRepository _sources;
    private readonly IApiRequestLog _log;
    private readonly IApiIdempotencyStore _idempotency;
    private readonly IApiSecretProtector _protector;
    private readonly IPageCounter _pages;
    private readonly ISecureTokenService _tokens;
    private readonly ApiRateLimiter _rateLimiter;
    private readonly ApiFailedAuthTracker _failedAuth;
    private readonly AdminAuditLog _audit;
    private readonly IMediator _mediator;
    private readonly IOptionsMonitor<ApiIntakeOptions> _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<InboundUploadService> _logger;

    public InboundUploadService(
        IApiSourceRepository sources,
        IApiRequestLog log,
        IApiIdempotencyStore idempotency,
        IApiSecretProtector protector,
        IPageCounter pages,
        ISecureTokenService tokens,
        ApiRateLimiter rateLimiter,
        ApiFailedAuthTracker failedAuth,
        AdminAuditLog audit,
        IMediator mediator,
        IOptionsMonitor<ApiIntakeOptions> options,
        TimeProvider clock,
        ILogger<InboundUploadService> logger)
    {
        _sources = sources;
        _log = log;
        _idempotency = idempotency;
        _protector = protector;
        _pages = pages;
        _tokens = tokens;
        _rateLimiter = rateLimiter;
        _failedAuth = failedAuth;
        _audit = audit;
        _mediator = mediator;
        _options = options;
        _clock = clock;
        _logger = logger;
    }

    public async Task<InboundResult> UploadAsync(InboundUploadRequest request, CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow();
        var ip = request.CallerIp?.ToString() ?? "unknown";
        var fileName = request.Files.Count > 0 ? request.Files[0].FileName : null;
        var call = new CallInfo(ip, fileName, request.ExternalReference, now);

        // 1-6: who is calling
        var (source, failure) = await AuthenticateAsync(request.PublicId, request.CallerIp, request.ApiKey, call, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        if (source!.SigningEnabled)
        {
            var check = HmacSignatureVerifier.Check(request.Timestamp, request.Signature, request.Body, Secrets(source, now), now);
            if (check != SignatureCheck.Valid)
            {
                var code = check switch
                {
                    SignatureCheck.Missing => InboundErrorCodes.SignatureMissing,
                    SignatureCheck.Expired => InboundErrorCodes.SignatureExpired,
                    _ => InboundErrorCodes.SignatureInvalid
                };
                return await RejectAuthAsync(source, call, 401, code, audit: true, cancellationToken);
            }
        }

        // 7-9: may this source send now
        if (!source.Enabled)
        {
            return await RejectAsync(source, call, 403, InboundErrorCodes.SourceDisabled, "This source is disabled.", null, cancellationToken);
        }

        if (_rateLimiter.TryAcquire(source.TenantId, source.Id, now) is { } wait)
        {
            return await RejectAsync(source, call, 429, InboundErrorCodes.RateLimited, "Too many requests. Wait and try again.", wait, cancellationToken);
        }

        var quota = _options.CurrentValue.Quota;
        var usedBefore = 0;
        if (quota.MonthlyPageLimit > 0)
        {
            usedBefore = await _log.SumAcceptedPagesAsync(source.TenantId, MonthStart(now), cancellationToken);
            if (usedBefore >= quota.MonthlyPageLimit && !quota.AllowOverage)
            {
                return await RejectAsync(source, call, 403, InboundErrorCodes.QuotaExceeded, "The monthly page limit has been reached.", null, cancellationToken);
            }
        }

        // 10-13: what was sent
        var key = request.IdempotencyKey;
        if (key is not null && key.Length > ApiIntakeRules.MaxIdempotencyKeyLength)
        {
            return await RejectAsync(source, call, 400, InboundErrorCodes.InvalidField, "Idempotency-Key can have at most 100 characters.", null, cancellationToken);
        }

        if (request.ExternalReference is not null && request.ExternalReference.Length > ApiIntakeRules.MaxExternalReferenceLength)
        {
            return await RejectAsync(source, call, 400, InboundErrorCodes.InvalidField, "externalReference can have at most 200 characters.", null, cancellationToken);
        }

        if (!request.IsMultipart || request.Files.Count < 1 || request.Files.Count > ApiIntakeRules.MaxBatchFiles)
        {
            return await RejectAsync(source, call, 400, InboundErrorCodes.FileMissing,
                $"Send between 1 and {ApiIntakeRules.MaxBatchFiles} files in the form field \"file\".", null, cancellationToken);
        }

        // Validate every file up-front: a single bad file rejects the whole request with the
        // status code that best describes it (413 / 422 / 415). This matches the documented
        // behaviour and keeps clients from having to figure out which of N files failed.
        var entries = new List<(InboundFile File, byte[] Content, InboundFileKind Kind, string StoredName, int Pages, string Sha256)>(request.Files.Count);
        var maxPages = _options.CurrentValue.EffectiveMaxPages;
        foreach (var file in request.Files)
        {
            var content = file.Content;
            if (content.LongLength > source.MaxFileSizeMb * 1024L * 1024L)
            {
                return await RejectAsync(source, call, 413, InboundErrorCodes.FileTooLarge, $"\"{file.FileName}\" is larger than {source.MaxFileSizeMb} MB.", null, cancellationToken);
            }
            if (content.Length == 0)
            {
                return await RejectAsync(source, call, 422, InboundErrorCodes.FileUnreadable, $"\"{file.FileName}\" is empty, damaged or password-protected.", null, cancellationToken);
            }
            var kind = InboundFileSniffer.Detect(content);
            if (kind == InboundFileKind.Unsupported)
            {
                return await RejectAsync(source, call, 415, InboundErrorCodes.UnsupportedFileType, $"\"{file.FileName}\" is not a supported file type. Only PDF, JPG and PNG are accepted.", null, cancellationToken);
            }
            var pages = _pages.Count(kind, content);
            if (pages.Status != PageCountStatus.Ok)
            {
                return await RejectAsync(source, call, 422, InboundErrorCodes.FileUnreadable, $"\"{file.FileName}\" is empty, damaged or password-protected.", null, cancellationToken);
            }
            if (pages.Pages > maxPages)
            {
                return await RejectAsync(source, call, 422, InboundErrorCodes.PageLimitExceeded, $"\"{file.FileName}\" has {pages.Pages} pages; the limit is {maxPages}.", null, cancellationToken);
            }
            entries.Add((file, content, kind, InboundFileSniffer.SafeFileName(file.FileName, kind), pages.Pages, Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant()));
        }

        // 14: idempotency. A batch is identified by the hash of all its file hashes in order, so a retry
        // with the same key and the same files replays the stored response; different files give 409.
        var requestHash = request.Files.Count == 1
            ? entries[0].Sha256
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|", entries.Select(e => e.Sha256))))).ToLowerInvariant();
        if (key is not null)
        {
            var existing = await _idempotency.GetAsync(source.Id, key, now, cancellationToken);
            if (existing is not null)
            {
                if (!string.Equals(existing.FileSha256, requestHash, StringComparison.Ordinal))
                {
                    return await RejectAsync(source, call, 409, InboundErrorCodes.IdempotencyConflict, "This Idempotency-Key was already used with different file(s).", null, cancellationToken);
                }
                await LogAsync(source, call, InboundErrorCodes.IdempotentReplay, 202, existing.DocumentId, 0, cancellationToken);
                return new InboundResult(202, null, null, existing.ResponseJson, null, StatusPath(source, existing.DocumentId), true);
            }
        }

        // 17: ingest. Single-file keeps the legacy response shape (InboundAcceptedDto) so
        // existing clients keep working; multi-file returns the batch DTO.
        var totalPages = entries.Sum(e => e.Pages);
        if (request.Files.Count == 1)
        {
            var entry = entries[0];
            Guid documentId;
            try
            {
                var response = await _mediator.Send(new UploadDocumentCommand(new UploadDocumentRequest
                {
                    TenantId = source.TenantId,
                    FileName = entry.StoredName,
                    ContentType = InboundFileSniffer.ContentType(entry.Kind),
                    ContentBytes = entry.Content,
                    SourceSystem = ApiIntakeRules.SourceSystem
                }), cancellationToken);
                documentId = response.DocumentId;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "REST API source {SourceId}: the document could not be stored.", source.Id);
                return await RejectAsync(source, call, 503, InboundErrorCodes.ServiceUnavailable, "The document could not be stored. Try again with the same Idempotency-Key.", null, cancellationToken);
            }
            var statusPath = StatusPath(source, documentId);
            var json = JsonSerializer.Serialize(new InboundAcceptedDto(documentId, "Queued", request.ExternalReference, now, statusPath), Json);
            await LogAsync(source, call with { FileName = entry.StoredName }, InboundErrorCodes.Accepted, 202, documentId, entry.Pages, cancellationToken);
            if (key is not null && !await _idempotency.TryAddAsync(new ApiIdempotencyEntry(source.Id, key, entry.Sha256, documentId, json, now), cancellationToken))
            {
                _logger.LogWarning("REST API source {SourceId}: two requests with the same Idempotency-Key arrived together; both were stored.", source.Id);
            }
            await AuditQuotaAsync(source, quota, usedBefore, totalPages, cancellationToken);
            _logger.LogInformation("REST API source {SourceId} accepted document {DocumentId} ({Pages} pages, {Bytes} bytes).", source.Id, documentId, entry.Pages, entry.Content.Length);
            return new InboundResult(202, null, null, json, null, statusPath, false);
        }

        var items = new List<InboundAcceptedItemDto>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            Guid documentId;
            try
            {
                var response = await _mediator.Send(new UploadDocumentCommand(new UploadDocumentRequest
                {
                    TenantId = source.TenantId,
                    FileName = entry.StoredName,
                    ContentType = InboundFileSniffer.ContentType(entry.Kind),
                    ContentBytes = entry.Content,
                    SourceSystem = ApiIntakeRules.SourceSystem
                }), cancellationToken);
                documentId = response.DocumentId;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "REST API source {SourceId}: document #{Index} (\"{FileName}\") could not be stored.", source.Id, i + 1, entry.File.FileName);
                return await RejectAsync(source, call, 503, InboundErrorCodes.ServiceUnavailable,
                    $"\"{entry.File.FileName}\" could not be stored. Retry the request; files accepted before this one stay imported.", null, cancellationToken);
            }
            var statusPath = StatusPath(source, documentId);
            items.Add(new InboundAcceptedItemDto(documentId, "Queued", request.ExternalReference, entry.File.FileName, now, statusPath));
            await LogAsync(source, call with { FileName = entry.StoredName }, InboundErrorCodes.Accepted, 202, documentId, entry.Pages, cancellationToken);
        }
        var batchJson = JsonSerializer.Serialize(new InboundAcceptedBatchDto("Queued", request.ExternalReference, now, items), Json);
        await AuditQuotaAsync(source, quota, usedBefore, totalPages, cancellationToken);
        _logger.LogInformation("REST API source {SourceId} accepted {Count} documents ({Pages} total pages).", source.Id, items.Count, totalPages);
        var firstStatusPath = items[0].StatusUrl;
        if (key is not null && !await _idempotency.TryAddAsync(new ApiIdempotencyEntry(source.Id, key, requestHash, items[0].DocumentId, batchJson, now), cancellationToken))
        {
            _logger.LogWarning("REST API source {SourceId}: two requests with the same Idempotency-Key arrived together; both were stored.", source.Id);
        }
        return new InboundResult(202, null, null, batchJson, null, firstStatusPath, false);
    }

    public async Task<InboundResult> GetStatusAsync(InboundStatusRequest request, CancellationToken cancellationToken = default)
    {
        var now = _clock.GetUtcNow();
        var call = new CallInfo(request.CallerIp?.ToString() ?? "unknown", null, null, now);
        var (source, failure) = await AuthenticateAsync(request.PublicId, request.CallerIp, request.ApiKey, call, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        if (!source!.Enabled)
        {
            return InboundResult.Error(403, InboundErrorCodes.SourceDisabled, "This source is disabled.");
        }

        var record = await _log.FindAcceptedAsync(source.Id, request.DocumentId, cancellationToken);
        var status = record is null ? null : await _mediator.Send(new GetDocumentStatusQuery(request.DocumentId, source.TenantId), cancellationToken);
        if (record is null || status is null)
        {
            return InboundResult.Error(404, InboundErrorCodes.DocumentNotFound, "No document with this id was received through this source.");
        }

        var mapped = MapStatus(status.DocumentStatus, status.CurrentStage);
        object? fields = null;
        if (mapped == "Completed")
        {
            fields = await _mediator.Send(new GetDocumentFieldsQuery(request.DocumentId, source.TenantId), cancellationToken);
        }

        var failureDto = mapped switch
        {
            "Failed" => new InboundFailureDto("ProcessingFailed", status.Messages.LastOrDefault() ?? "Processing failed."),
            "Rejected" => new InboundFailureDto("RejectedInReview", status.Messages.LastOrDefault() ?? "A reviewer rejected the document."),
            _ => null
        };
        var completedAt = mapped == "Completed" ? new DateTimeOffset(DateTime.SpecifyKind(status.LastUpdated, DateTimeKind.Utc)) : (DateTimeOffset?)null;
        var dto = new InboundStatusDto(request.DocumentId, mapped, status.CurrentStage, record.ExternalReference, record.OccurredOn, completedAt, fields, failureDto);
        return new InboundResult(200, null, null, JsonSerializer.Serialize(dto, Json), null, null, false);
    }

    /// <summary>Maps the document status to the caller-facing status of FR-18. Unknown values count as Processing.</summary>
    public static string MapStatus(string? documentStatus, string? currentStage)
    {
        var status = (documentStatus ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        var stage = (currentStage ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        return status switch
        {
            "reviewrequired" or "needsreview" or "inreview" => "InReview",
            "completed" or "ready" or "archived" or "approved" or "exported" => "Completed",
            "failed" => "Failed",
            "rejected" => "Rejected",
            _ => stage is "queued" or "registered" or "" ? "Queued" : "Processing"
        };
    }

    private sealed record CallInfo(string Ip, string? FileName, string? ExternalReference, DateTimeOffset Now);

    /// <summary>Steps 1-5 of section 3. Returns the source, or a failure result.</summary>
    private async Task<(ApiSource? Source, InboundResult? Failure)> AuthenticateAsync(
        string publicId, IPAddress? callerIp, string? apiKey, CallInfo call, CancellationToken cancellationToken)
    {
        if (_failedAuth.BlockedFor(call.Ip, call.Now) is { } blocked)
        {
            return (null, InboundResult.Error(429, InboundErrorCodes.RateLimited, "Too many requests. Wait and try again.", blocked));
        }

        var source = ApiCredentialGenerator.IsPublicId(publicId) ? await _sources.FindByPublicIdAsync(publicId, cancellationToken) : null;
        if (source is null)
        {
            _failedAuth.RecordFailure(call.Ip, call.Now);
            _logger.LogWarning("Inbound request for unknown source id from {CallerIp}.", call.Ip);
            return (null, InboundResult.Error(401, InboundErrorCodes.ApiKeyInvalid, NotAuthenticated));
        }

        if (!IpAllowList.Allows(source.AllowedIpRanges, callerIp))
        {
            await _audit.WriteAsync(ApiIntakeAudit.RequestRejected, Caller(call), Target(source), $"{InboundErrorCodes.IpNotAllowed} from {call.Ip}", cancellationToken);
            return (source, await RejectAsync(source, call, 403, InboundErrorCodes.IpNotAllowed, "Requests from this address are not allowed for this source.", null, cancellationToken));
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return (source, await RejectAuthAsync(source, call, 401, InboundErrorCodes.ApiKeyMissing, audit: false, cancellationToken));
        }

        var hash = _tokens.Hash(apiKey.Trim());
        var matches = ApiKeyComparer.Matches(hash, source.ApiKeyHash)
            || (source.IsPreviousApiKeyActive(call.Now) && ApiKeyComparer.Matches(hash, source.PreviousApiKeyHash));
        if (!matches)
        {
            return (source, await RejectAuthAsync(source, call, 401, InboundErrorCodes.ApiKeyInvalid, audit: true, cancellationToken));
        }

        return (source, null);
    }

    private IReadOnlyList<string> Secrets(ApiSource source, DateTimeOffset now)
    {
        var secrets = new List<string>();
        try
        {
            if (source.HmacSecretProtected is not null)
            {
                secrets.Add(_protector.Unprotect(source.HmacSecretProtected));
            }

            if (source.IsPreviousHmacSecretActive(now) && source.PreviousHmacSecretProtected is not null)
            {
                secrets.Add(_protector.Unprotect(source.PreviousHmacSecretProtected));
            }
        }
        catch (CryptographicException ex)
        {
            // The Data Protection key ring changed (for example a new server without the shared key folder). Signatures cannot be checked.
            _logger.LogError(ex, "REST API source {SourceId}: the HMAC secret could not be decrypted. Regenerate it or restore the key ring.", source.Id);
        }

        return secrets;
    }

    private async Task<InboundResult> RejectAuthAsync(ApiSource source, CallInfo call, int status, string code, bool audit, CancellationToken cancellationToken)
    {
        _failedAuth.RecordFailure(call.Ip, call.Now);
        if (audit)
        {
            await _audit.WriteAsync(ApiIntakeAudit.RequestRejected, Caller(call), Target(source), $"{code} from {call.Ip}", cancellationToken);
        }

        return await RejectAsync(source, call, status, code, NotAuthenticated, null, cancellationToken);
    }

    private async Task<InboundResult> RejectAsync(ApiSource source, CallInfo call, int status, string code, string detail, int? retryAfter, CancellationToken cancellationToken)
    {
        await LogAsync(source, call, code, status, null, 0, cancellationToken);
        _logger.LogInformation("REST API source {SourceId} rejected a request from {CallerIp}: {Code}.", source.Id, call.Ip, code);
        return InboundResult.Error(status, code, detail, retryAfter);
    }

    private Task LogAsync(ApiSource source, CallInfo call, string code, int status, Guid? documentId, int pages, CancellationToken cancellationToken) =>
        _log.AddAsync(new ApiRequestRecord(
            Guid.NewGuid(),
            source.TenantId,
            source.Id,
            call.Now,
            code,
            status,
            Truncate(call.FileName, 260),
            Truncate(call.ExternalReference, ApiIntakeRules.MaxExternalReferenceLength),
            documentId,
            pages,
            call.Ip), cancellationToken);

    private async Task AuditQuotaAsync(ApiSource source, ApiQuotaOptions quota, int usedBefore, int pages, CancellationToken cancellationToken)
    {
        if (quota.MonthlyPageLimit <= 0)
        {
            return;
        }

        var limit = quota.MonthlyPageLimit;
        var after = usedBefore + pages;
        var warnAt = (int)Math.Ceiling(limit * 0.8);
        var actor = new AdminActor(null, "REST API usage");
        if (usedBefore < warnAt && after >= warnAt && after < limit)
        {
            await _audit.WriteAsync(ApiIntakeAudit.UsageWarning, actor, Target(source), $"{after} of {limit} pages used this month.", cancellationToken);
            _logger.LogWarning("REST API usage reached 80%: {Used} of {Limit} pages this month.", after, limit);
        }

        if (usedBefore < limit && after >= limit)
        {
            await _audit.WriteAsync(ApiIntakeAudit.UsageLimitReached, actor, Target(source), $"{after} of {limit} pages used this month.", cancellationToken);
            _logger.LogWarning("REST API usage reached the monthly limit: {Used} of {Limit} pages.", after, limit);
        }
    }

    private static DateTimeOffset MonthStart(DateTimeOffset now)
    {
        var utc = now.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private static string StatusPath(ApiSource source, Guid documentId) => $"{ApiSourceDto.PathFor(source.PublicId)}/documents/{documentId}";

    private static string? Truncate(string? value, int max) => value is null ? null : value.Length <= max ? value : value[..max];

    private static AdminActor Caller(CallInfo call) => new(null, $"REST API caller {call.Ip}");

    private static AuditTarget Target(ApiSource source) => new("ApiSource", source.Id.ToString(), source.Name);
}
