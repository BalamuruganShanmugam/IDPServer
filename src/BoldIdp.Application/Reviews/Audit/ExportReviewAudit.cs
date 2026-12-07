using System.Globalization;
using System.Text;
using System.Text.Json;
using BoldIdp.Application.Abstractions.Repositories;
using BoldIdp.Application.Reviews.Authorization;
using BoldIdp.Application.Reviews.Contracts;
using BoldIdp.Application.Reviews.Errors;
using FluentValidation;
using MediatR;

namespace BoldIdp.Application.Reviews.Audit;

public sealed record ReviewAuditExportDocument(
    Guid ReviewId,
    DateTime ExportedAt,
    int RetentionYears,
    int TotalCount,
    bool IntegrityVerified,
    IReadOnlyList<ReviewAuditEntryDto> Items);

public sealed record ReviewAuditExportResult(byte[] Content, string ContentType, string FileName);

/// <summary>Export of the whole filtered trail (no paging), ascending. <see cref="Format"/> is json or csv (S-004R §8.4).</summary>
public sealed record ExportReviewAuditQuery(
    Guid TenantId, Guid ReviewId, string? Format = "json", string? EventType = null, string? FieldId = null,
    string? From = null, string? To = null) : IRequest<ReviewAuditExportResult>, BoldIdp.Application.Reviews.Authorization.IReviewScopedRequest
{
    public string ScopePermission => BoldIdp.Application.Reviews.Authorization.ReviewPermissions.AuditRead;
}

public sealed class ExportReviewAuditQueryValidator : AbstractValidator<ExportReviewAuditQuery>
{
    public ExportReviewAuditQueryValidator()
    {
        RuleFor(x => x.Format).Must(v => v is not null && (v.Equals("json", StringComparison.OrdinalIgnoreCase) || v.Equals("csv", StringComparison.OrdinalIgnoreCase)))
            .OverridePropertyName("format").WithMessage("format must be 'json' or 'csv'.").WithErrorCode("InvalidValue");
        RuleFor(x => x.FieldId).Must(v => Guid.TryParse(v, out _)).When(x => !string.IsNullOrWhiteSpace(x.FieldId))
            .OverridePropertyName("fieldId").WithMessage("fieldId must be a guid.").WithErrorCode("InvalidValue");
        RuleFor(x => x.From).Must(v => TryDate(v, out _)).When(x => !string.IsNullOrWhiteSpace(x.From))
            .OverridePropertyName("from").WithMessage("from must be an ISO 8601 date-time.").WithErrorCode("InvalidValue");
        RuleFor(x => x.To).Must(v => TryDate(v, out _)).When(x => !string.IsNullOrWhiteSpace(x.To))
            .OverridePropertyName("to").WithMessage("to must be an ISO 8601 date-time.").WithErrorCode("InvalidValue");
        RuleFor(x => x).Must(x => !TryDate(x.From, out var f) || !TryDate(x.To, out var t) || f <= t)
            .OverridePropertyName("from").WithMessage("from must not be after to.").WithErrorCode("InvalidRange");
    }

    internal static bool TryDate(string? v, out DateTime value) =>
        DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out value);
}

public sealed class ExportReviewAuditQueryHandler : IRequestHandler<ExportReviewAuditQuery, ReviewAuditExportResult>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly string[] Header =
    {
        "auditId", "reviewId", "tenantId", "eventType", "occurredAt", "actorId", "fieldId", "fieldName",
        "beforeValue", "afterValue", "beforeStatus", "afterStatus", "metadata", "signature", "signatureKeyId"
    };

    private readonly ReviewTenantGuard _guard;
    private readonly IReviewAuditRepository _audit;
    private readonly IAuditIntegrityService _integrity;
    private readonly IAuditRetentionPolicy _retention;
    private readonly BoldIdp.Domain.IDocumentRepository? _documents;
    private readonly IAuditRequestContext? _context;

    public ExportReviewAuditQueryHandler(ReviewTenantGuard guard, IReviewAuditRepository audit, IAuditIntegrityService integrity, IAuditRetentionPolicy retention,
        BoldIdp.Domain.IDocumentRepository? documents = null, IAuditRequestContext? context = null)
    {
        _documents = documents;
        _context = context;
        _guard = guard;
        _audit = audit;
        _integrity = integrity;
        _retention = retention;
    }

    public async Task<ReviewAuditExportResult> Handle(ExportReviewAuditQuery request, CancellationToken cancellationToken)
    {
        var review = await _guard.GetReviewAsync(request.TenantId, request.ReviewId, cancellationToken);
        DateTime? from = ExportReviewAuditQueryValidator.TryDate(request.From, out var f) ? f : null;
        DateTime? to = ExportReviewAuditQueryValidator.TryDate(request.To, out var t) ? t : null;
        var entries = await _audit.GetAuditEntriesAsync(request.TenantId,
            new ReviewAuditQuery(ReviewId: request.ReviewId, EventType: string.IsNullOrWhiteSpace(request.EventType) ? null : request.EventType, From: from, To: to,
                FieldId: Guid.TryParse(request.FieldId, out var fieldId) ? fieldId : null),
            cancellationToken);

        // Tampered or unsigned entries must never be exported silently.
        var failed = entries.Where(e => !_integrity.Verify(e)).Select(e => e.Id).ToArray();
        if (failed.Length > 0)
        {
            throw new AuditIntegrityException(failed);
        }

        var items = entries.Select(GetReviewAuditQueryHandler.ToDto).ToArray();
        var stamp = DateTime.UtcNow;
        var csv = string.Equals(request.Format, "csv", StringComparison.OrdinalIgnoreCase);
        var result = csv
            ? new ReviewAuditExportResult(Encoding.UTF8.GetBytes(ToCsv(items)), "text/csv", $"review-{request.ReviewId}-audit.csv")
            : new ReviewAuditExportResult(
                JsonSerializer.SerializeToUtf8Bytes(new ReviewAuditExportDocument(request.ReviewId, stamp, _retention.Metadata.RetentionYears, items.Length, true, items), Json),
                "application/json", $"review-{request.ReviewId}-audit.json");

        // The review ledger is signed and append-only, so the export is recorded on the document's audit trail (it appears in the document history).
        if (_documents is not null && await _documents.GetByIdAsync(review.DocumentId, cancellationToken) is { } document)
        {
            await BoldIdp.Application.Documents.ExportAuditRecorder.RecordAsync(_documents, document,
                BoldIdp.Application.Documents.ExportAuditRecorder.ReviewAuditExport, csv ? "csv" : "json", _context?.UserId?.ToString(), cancellationToken);
        }

        return result;
    }

    internal static string ToCsv(IReadOnlyList<ReviewAuditEntryDto> items)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(',', Header)).Append("\r\n");
        foreach (var e in items)
        {
            var c = e.FieldChanges.FirstOrDefault();
            var meta = JsonSerializer.Serialize(e.Metadata.OrderBy(k => k.Key, StringComparer.Ordinal).ToDictionary(k => k.Key, k => k.Value));
            var cells = new[]
            {
                e.AuditId.ToString(), e.ReviewId.ToString(), e.TenantId.ToString(), e.EventType,
                e.OccurredAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), e.Actor.Id?.ToString(),
                c?.FieldId.ToString(), c?.FieldName, c?.Before.FieldValue, c?.After.FieldValue,
                c?.Before.ValidationStatus, c?.After.ValidationStatus, meta, e.Signature, e.SignatureKeyId
            };
            sb.Append(string.Join(',', cells.Select(Escape))).Append("\r\n");
        }

        return sb.ToString();
    }

    // RFC 4180 quoting plus neutralisation of spreadsheet formula injection (leading = + - @ tab CR).
    private static string Escape(string? v)
    {
        if (string.IsNullOrEmpty(v))
        {
            return string.Empty;
        }

        if (v[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            v = "'" + v;
        }

        return v.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }
}
