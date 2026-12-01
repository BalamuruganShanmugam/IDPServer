using System.ComponentModel.DataAnnotations;

namespace BoldIdp.Api.Controllers;

/// <summary>
/// Represents the multipart upload payload for document ingestion.
/// </summary>
public sealed class UploadDocumentForm
{
    /// <summary>
    /// Gets or sets the tenant identifier. Optional and currently ignored: uploads use the default tenant until tenant configuration exists.
    /// </summary>
    public Guid TenantId { get; init; }

    /// <summary>
    /// Gets or sets the user identifier associated with the upload.
    /// </summary>
    public Guid? UserId { get; init; }

    /// <summary>
    /// Gets or sets the uploaded document.
    /// </summary>
    [Required]
    public IFormFile? Document { get; init; }

    /// <summary>
    /// Gets or sets the source system name.
    /// </summary>
    public string? SourceSystem { get; init; }

    /// <summary>
    /// Gets or sets the source document type.
    /// </summary>
    public string? SourceDocumentType { get; init; }
}
