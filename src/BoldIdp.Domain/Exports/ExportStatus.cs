using System.Text.Json.Serialization;

namespace BoldIdp.Domain.Exports;

/// <summary>Lifecycle of an <see cref="ExportJob"/> (S-009A §4). Serialized by name.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExportStatus>))]
public enum ExportStatus
{
    Pending = 0,
    Queued = 1,
    Exporting = 2,
    Exported = 3,
    Failed = 4,
    FailedPermanent = 5
}
