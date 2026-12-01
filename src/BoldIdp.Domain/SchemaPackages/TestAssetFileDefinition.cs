namespace BoldIdp.Domain.SchemaPackages;

/// <summary>Uploaded test asset file metadata and content stored in-package as base64 text.</summary>
public sealed record TestAssetFileDefinition
{
    private const int MaxFileNameLength = 255;

    public TestAssetFileDefinition(string fileName, string contentBase64, DateTimeOffset uploadedDate)
    {
        ValidateFileName(fileName);
        if (string.IsNullOrWhiteSpace(contentBase64))
            throw new ArgumentException("File content is required.", nameof(contentBase64));

        try
        {
            _ = Convert.FromBase64String(contentBase64);
        }
        catch (FormatException ex)
        {
            throw new ArgumentException("File content must be valid base64.", nameof(contentBase64), ex);
        }

        FileName = fileName.Trim();
        ContentBase64 = contentBase64;
        UploadedDate = uploadedDate;
    }

    public string FileName { get; }
    public string ContentBase64 { get; }
    public DateTimeOffset UploadedDate { get; }

    private static void ValidateFileName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("File name is required.", nameof(value));
        if (value.Length > MaxFileNameLength
            || value.Contains('/') || value.Contains('\\') || value.Contains("..", StringComparison.Ordinal)
            || value.Any(char.IsControl))
            throw new ArgumentException("File name must be a plain file name.", nameof(value));
    }
}
