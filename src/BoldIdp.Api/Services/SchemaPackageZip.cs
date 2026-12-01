using System.IO.Compression;
using System.Text;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Application.SchemaPackages.Catalog;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Api.Services;

/// <summary>Converts between a zip archive and a package file set. Reading is bounded so a hostile archive cannot exhaust memory.</summary>
public static class SchemaPackageZip
{
    public static byte[] Write(IEnumerable<SchemaPackageFile> files, ExportCompressionLevel compressionLevel = ExportCompressionLevel.Optimal)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in files)
            {
                var entry = zip.CreateEntry(file.Path, ToCompressionLevel(compressionLevel));
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(file.Content);
            }
        }

        return stream.ToArray();
    }

    /// <summary>Reads a zip into a file set. Returns null with a reason when the archive is unreadable or exceeds the limits.</summary>
    public static (IReadOnlyList<SchemaPackageFile>? Files, string? Error) Read(Stream zipStream, SchemaPackageValidationOptions limits)
    {
        try
        {
            using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
            var entries = zip.Entries.Where(e => !e.FullName.EndsWith('/')).ToList();
            if (entries.Count > limits.MaxFileCount)
                return (null, $"The archive has {entries.Count} files; the limit is {limits.MaxFileCount}.");

            // The declared sizes are checked first, but they can lie, so the bytes actually read are bounded too.
            if (entries.Sum(e => e.Length) > limits.MaxPackageSizeBytes)
                return (null, $"The archive expands beyond {limits.MaxPackageSizeBytes} bytes.");

            var files = new List<SchemaPackageFile>(entries.Count);
            long total = 0;
            foreach (var entry in entries)
            {
                if (entry.Length > limits.MaxFileSizeBytes)
                    return (null, $"'{Safe(entry.FullName)}' exceeds {limits.MaxFileSizeBytes} bytes.");

                using var input = entry.Open();
                using var buffer = new MemoryStream();
                var chunk = new byte[8192];
                int read;
                while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
                {
                    total += read;
                    if (buffer.Length + read > limits.MaxFileSizeBytes || total > limits.MaxPackageSizeBytes)
                        return (null, "The archive expands beyond the allowed size.");
                    buffer.Write(chunk, 0, read);
                }

                files.Add(new SchemaPackageFile(entry.FullName, new UTF8Encoding(false, true).GetString(buffer.GetBuffer(), 0, (int)buffer.Length)));
            }

            return (files, null);
        }
        catch (Exception ex) when (ex is InvalidDataException or DecoderFallbackException or NotSupportedException or ArgumentException or IOException)
        {
            return (null, "The file is not a valid package archive.");
        }
    }

    private static CompressionLevel ToCompressionLevel(ExportCompressionLevel compressionLevel) => compressionLevel switch
    {
        ExportCompressionLevel.None => CompressionLevel.NoCompression,
        ExportCompressionLevel.Fastest => CompressionLevel.Fastest,
        ExportCompressionLevel.Optimal => CompressionLevel.Optimal,
        ExportCompressionLevel.Smallest => CompressionLevel.Optimal,
        _ => CompressionLevel.Optimal
    };

    private static string Safe(string value) => new(value.Where(c => !char.IsControl(c)).Take(120).ToArray());
}
