using BoldIdp.Domain;

namespace BoldIdp.Application.Processing;

/// <summary>Reads the business failure reason (IDP-273473) that the processor recorded in a failed document's history.</summary>
public static class DocumentFailureInfo
{
    /// <summary>The newest recorded file-level reason, or null when the document failed for another reason or has not failed.</summary>
    public static DocumentFailureReasons.Reason? FileLevelReason(DocumentContext document)
    {
        if (document.Status != DocumentStatus.Failed) return null;

        var code = document.AuditTrail
            .Where(a => a.Metadata.ContainsKey(DocumentFailureReasons.MetadataKey))
            .OrderByDescending(a => a.CreatedAtUtc)
            .Select(a => a.Metadata[DocumentFailureReasons.MetadataKey])
            .FirstOrDefault();
        return DocumentFailureReasons.TryGet(code, out var reason) ? reason : null;
    }
}
