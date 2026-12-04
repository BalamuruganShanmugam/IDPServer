using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace BoldIdp.Application.Exports;

/// <summary>One worksheet: a name and its rows, the first row being the header (shown bold).</summary>
public sealed record XlsxSheet(string Name, IReadOnlyList<IReadOnlyList<string?>> Rows);

/// <summary>
/// Writes a minimal Office Open XML workbook (.xlsx) with .NET only: text cells, a bold header row, one sheet per <see cref="XlsxSheet"/>.
/// Used for the document "Export Data" download and SFTP Excel files.
/// </summary>
public static class XlsxWriter
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Pkg = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";

    public static byte[] Build(IReadOnlyList<XlsxSheet> sheets)
    {
        ArgumentNullException.ThrowIfNull(sheets);
        if (sheets.Count == 0) sheets = [new XlsxSheet("Sheet1", [])];
        var names = UniqueNames(sheets.Select(s => s.Name));

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "[Content_Types].xml", new XElement(Types + "Types",
                new XElement(Types + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(Types + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                new XElement(Types + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
                new XElement(Types + "Override", new XAttribute("PartName", "/xl/styles.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml")),
                sheets.Select((_, i) => new XElement(Types + "Override", new XAttribute("PartName", $"/xl/worksheets/sheet{i + 1}.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")))));

            Add(zip, "_rels/.rels", new XElement(Pkg + "Relationships",
                new XElement(Pkg + "Relationship", new XAttribute("Id", "rId1"), new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"), new XAttribute("Target", "xl/workbook.xml"))));

            Add(zip, "xl/workbook.xml", new XElement(Main + "workbook", new XAttribute(XNamespace.Xmlns + "r", Rel),
                new XElement(Main + "sheets", sheets.Select((_, i) => new XElement(Main + "sheet",
                    new XAttribute("name", names[i]), new XAttribute("sheetId", i + 1), new XAttribute(Rel + "id", $"rId{i + 1}"))))));

            Add(zip, "xl/_rels/workbook.xml.rels", new XElement(Pkg + "Relationships",
                sheets.Select((_, i) => new XElement(Pkg + "Relationship", new XAttribute("Id", $"rId{i + 1}"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"), new XAttribute("Target", $"worksheets/sheet{i + 1}.xml"))),
                new XElement(Pkg + "Relationship", new XAttribute("Id", $"rId{sheets.Count + 1}"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles"), new XAttribute("Target", "styles.xml"))));

            // Style 0 is plain text, style 1 is the bold header.
            Add(zip, "xl/styles.xml", new XElement(Main + "styleSheet",
                new XElement(Main + "fonts", new XAttribute("count", 2),
                    new XElement(Main + "font", new XElement(Main + "sz", new XAttribute("val", 11)), new XElement(Main + "name", new XAttribute("val", "Calibri"))),
                    new XElement(Main + "font", new XElement(Main + "b"), new XElement(Main + "sz", new XAttribute("val", 11)), new XElement(Main + "name", new XAttribute("val", "Calibri")))),
                new XElement(Main + "fills", new XAttribute("count", 2),
                    new XElement(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "none"))),
                    new XElement(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "gray125")))),
                new XElement(Main + "borders", new XAttribute("count", 1), new XElement(Main + "border")),
                new XElement(Main + "cellStyleXfs", new XAttribute("count", 1), new XElement(Main + "xf")),
                new XElement(Main + "cellXfs", new XAttribute("count", 2),
                    new XElement(Main + "xf", new XAttribute("fontId", 0)),
                    new XElement(Main + "xf", new XAttribute("fontId", 1), new XAttribute("applyFont", 1)))));

            for (var i = 0; i < sheets.Count; i++) Add(zip, $"xl/worksheets/sheet{i + 1}.xml", Sheet(sheets[i]));
        }

        return buffer.ToArray();
    }

    private static XElement Sheet(XlsxSheet sheet)
    {
        var rows = sheet.Rows.Select((row, r) => new XElement(Main + "row", new XAttribute("r", r + 1),
            row.Select((value, c) => new XElement(Main + "c", new XAttribute("r", $"{Column(c)}{r + 1}"), new XAttribute("t", "inlineStr"),
                r == 0 ? new XAttribute("s", 1) : null,
                new XElement(Main + "is", new XElement(Main + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), Clean(value)))))));
        var widest = sheet.Rows.Count == 0 ? 0 : sheet.Rows.Max(r => r.Count);
        var cols = widest == 0 ? null : new XElement(Main + "cols", Enumerable.Range(1, widest).Select(i => new XElement(Main + "col",
            new XAttribute("min", i), new XAttribute("max", i), new XAttribute("width", 28), new XAttribute("customWidth", 1))));
        return new XElement(Main + "worksheet", cols, new XElement(Main + "sheetData", rows));
    }

    /// <summary>A, B ... Z, AA, AB ...</summary>
    public static string Column(int index)
    {
        var name = string.Empty;
        for (var n = index + 1; n > 0; n = (n - 1) / 26) name = (char)('A' + ((n - 1) % 26)) + name;
        return name;
    }

    // Excel sheet names: at most 31 characters, none of : \ / ? * [ ], and unique ignoring case.
    private static List<string> UniqueNames(IEnumerable<string> raw)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var name in raw)
        {
            var clean = new string((name ?? string.Empty).Where(ch => ":\\/?*[]".IndexOf(ch) < 0).ToArray()).Trim().Trim('\'');
            if (clean.Length == 0) clean = "Sheet";
            if (clean.Length > 31) clean = clean[..31];
            var candidate = clean;
            for (var i = 2; !used.Add(candidate); i++)
            {
                var suffix = $" ({i})";
                candidate = (clean.Length + suffix.Length > 31 ? clean[..(31 - suffix.Length)] : clean) + suffix;
            }

            result.Add(candidate);
        }

        return result;
    }

    // Characters XML 1.0 cannot carry are dropped.
    private static string Clean(string? value) =>
        value is null ? string.Empty : new string(value.Where(ch => ch is '\t' or '\n' or '\r' || ch >= ' ').ToArray());

    private static void Add(ZipArchive zip, string path, XElement root)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(new XDeclaration("1.0", "UTF-8", "yes") + Environment.NewLine + root.ToString(SaveOptions.DisableFormatting));
    }
}
