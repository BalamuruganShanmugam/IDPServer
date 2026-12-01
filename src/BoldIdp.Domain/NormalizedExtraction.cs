namespace BoldIdp.Domain;

/// <summary>
/// Provider-independent extraction contract (FR-4B): Text, Fields, Tables, Entities, Metadata. Every extraction provider
/// maps its raw output into this model inside its own adapter; vendor types and raw JSON never cross that boundary.
/// It is an in-memory pipeline value for this phase and is not persisted. Collections are defensive copies and never null.
/// </summary>
public sealed class NormalizedExtractionResult
{
    public static NormalizedExtractionResult Empty { get; } = new(null, null, null, null, null);

    public NormalizedExtractionResult(
        string? text,
        IEnumerable<NormalizedField>? fields,
        IEnumerable<NormalizedTable>? tables,
        IEnumerable<NormalizedEntity>? entities,
        NormalizedMetadata? metadata,
        IEnumerable<NormalizedPageObject>? objects = null,
        IEnumerable<NormalizedFormField>? formFields = null,
        IEnumerable<NormalizedBarcode>? barcodes = null,
        IEnumerable<NormalizedPageInfo>? pages = null)
    {
        Text = text ?? string.Empty;
        Fields = (fields ?? []).Where(f => f is not null).ToArray();
        Tables = (tables ?? []).Where(t => t is not null).ToArray();
        Entities = (entities ?? []).Where(e => e is not null).ToArray();
        Metadata = metadata ?? NormalizedMetadata.Empty;
        Objects = (objects ?? []).Where(o => o is not null).ToArray();
        FormFields = (formFields ?? []).Where(f => f is not null).ToArray();
        Barcodes = (barcodes ?? []).Where(b => b is not null).ToArray();
        Pages = (pages ?? []).Where(p => p is not null).ToArray();
    }

    /// <summary>Page objects other than body text and tables (Header, Footer, Image, Number, Chart and any type the provider adds), with layout details.</summary>
    public IReadOnlyList<NormalizedPageObject> Objects { get; }

    /// <summary>Form controls detected by the provider (text area, checkbox, radio button, signature).</summary>
    public IReadOnlyList<NormalizedFormField> FormFields { get; }

    public IReadOnlyList<NormalizedBarcode> Barcodes { get; }

    public IReadOnlyList<NormalizedPageInfo> Pages { get; }

    /// <summary>Document text as produced by the provider, in reading order.</summary>
    public string Text { get; }

    public IReadOnlyList<NormalizedField> Fields { get; }

    public IReadOnlyList<NormalizedTable> Tables { get; }

    public IReadOnlyList<NormalizedEntity> Entities { get; }

    public NormalizedMetadata Metadata { get; }
}

/// <summary>A named value extracted from the document. <see cref="ProviderMetadata"/> carries opaque provider details as plain strings.</summary>
public sealed class NormalizedField
{
    public NormalizedField(
        string name,
        string value,
        decimal confidence,
        int? pageNumber = null,
        string? dataType = null,
        IReadOnlyDictionary<string, string>? providerMetadata = null)
    {
        Name = name ?? string.Empty;
        Value = value ?? string.Empty;
        Confidence = confidence;
        PageNumber = pageNumber;
        DataType = dataType;
        ProviderMetadata = providerMetadata is null
            ? new Dictionary<string, string>()
            : new Dictionary<string, string>(providerMetadata);
    }

    public string Name { get; }
    public string Value { get; }
    public decimal Confidence { get; }
    public int? PageNumber { get; }

    /// <summary>Provider-reported data type when one exists; null otherwise.</summary>
    public string? DataType { get; }

    public IReadOnlyDictionary<string, string> ProviderMetadata { get; }
}

/// <summary>A table: rows of cells in reading order. Used by invoice, purchase order, bank statement and tax classification.</summary>
public sealed class NormalizedTable
{
    public NormalizedTable(int? pageNumber, IEnumerable<NormalizedTableRow>? rows)
    {
        PageNumber = pageNumber;
        Rows = (rows ?? []).Where(r => r is not null).ToArray();
        ColumnCount = Rows.Count == 0 ? 0 : Rows.Max(r => r.Cells.Count);
    }

    public int? PageNumber { get; }
    public IReadOnlyList<NormalizedTableRow> Rows { get; }
    public int ColumnCount { get; }
}

public sealed class NormalizedTableRow
{
    public NormalizedTableRow(IEnumerable<NormalizedTableCell>? cells) =>
        Cells = (cells ?? []).Where(c => c is not null).ToArray();

    public IReadOnlyList<NormalizedTableCell> Cells { get; }
}

public sealed class NormalizedTableCell
{
    public NormalizedTableCell(string? text, int columnIndex, int rowSpan = 1, int colSpan = 1, int? rowStart = null, int? colStart = null,
        IReadOnlyList<double>? bounds = null)
    {
        Text = text ?? string.Empty;
        ColumnIndex = columnIndex;
        RowSpan = rowSpan < 1 ? 1 : rowSpan;
        ColSpan = colSpan < 1 ? 1 : colSpan;
        RowStart = rowStart;
        ColStart = colStart;
        Bounds = bounds is null ? [] : bounds.ToArray();
    }

    public int RowSpan { get; }
    public int ColSpan { get; }

    /// <summary>Provider-reported grid position; null when the provider gives none.</summary>
    public int? RowStart { get; }
    public int? ColStart { get; }

    /// <summary>Cell rectangle as reported by the provider; empty when absent.</summary>
    public IReadOnlyList<double> Bounds { get; }

    public string Text { get; }
    public int ColumnIndex { get; }
}

/// <summary>A named entity recognised by the provider (for example an organisation or date). Never inferred by the platform.</summary>
public sealed class NormalizedEntity
{
    public NormalizedEntity(string type, string value, decimal confidence)
    {
        Type = type ?? string.Empty;
        Value = value ?? string.Empty;
        Confidence = confidence;
    }

    public string Type { get; }
    public string Value { get; }
    public decimal Confidence { get; }
}

/// <summary>Provider, model and document-level facts. All members are plain values, never vendor types.</summary>
public sealed class NormalizedMetadata
{
    public static NormalizedMetadata Empty { get; } = new(null, null, 0, null);

    public NormalizedMetadata(string? providerName, string? modelName, int pageCount, IReadOnlyDictionary<string, string>? properties)
    {
        ProviderName = providerName ?? string.Empty;
        ModelName = modelName ?? string.Empty;
        PageCount = pageCount < 0 ? 0 : pageCount;
        Properties = properties is null
            ? new Dictionary<string, string>()
            : new Dictionary<string, string>(properties);
    }

    public string ProviderName { get; }
    public string ModelName { get; }
    public int PageCount { get; }
    public IReadOnlyDictionary<string, string> Properties { get; }
}

/// <summary>A page object that is neither body text nor a table. <see cref="Type"/> is the provider's own type string, so unknown types are preserved.</summary>
public sealed class NormalizedPageObject
{
    public NormalizedPageObject(string type, int? pageNumber, string? text, IReadOnlyList<double>? bounds, decimal? confidence,
        string? fontName = null, double? fontSize = null, int? fontStyle = null)
    {
        Type = type ?? string.Empty;
        PageNumber = pageNumber;
        Text = text ?? string.Empty;
        Bounds = bounds is null ? [] : bounds.ToArray();
        Confidence = confidence;
        FontName = fontName;
        FontSize = fontSize;
        FontStyle = fontStyle;
    }

    public string Type { get; }
    public int? PageNumber { get; }
    public string Text { get; }
    /// <summary>[X, Y, Width, Height] when the provider supplies it; otherwise empty.</summary>
    public IReadOnlyList<double> Bounds { get; }
    public decimal? Confidence { get; }
    public string? FontName { get; }
    public double? FontSize { get; }
    /// <summary>0 = Regular, 1 = Bold, 2 = Italic.</summary>
    public int? FontStyle { get; }
}

/// <summary>A detected form control. <see cref="Kind"/> is TextArea, Checkbox, RadioButton, Signature, or the raw provider value when unknown.</summary>
public sealed class NormalizedFormField
{
    public NormalizedFormField(string kind, int? pageNumber, IReadOnlyList<double>? bounds, decimal? confidence)
    {
        Kind = kind ?? string.Empty;
        PageNumber = pageNumber;
        Bounds = bounds is null ? [] : bounds.ToArray();
        Confidence = confidence;
    }

    public string Kind { get; }
    public int? PageNumber { get; }
    public IReadOnlyList<double> Bounds { get; }
    public decimal? Confidence { get; }
}

public sealed class NormalizedBarcode
{
    public NormalizedBarcode(string? barcodeType, string? value, int? pageNumber, IReadOnlyList<double>? bounds, decimal? confidence)
    {
        BarcodeType = barcodeType ?? string.Empty;
        Value = value ?? string.Empty;
        PageNumber = pageNumber;
        Bounds = bounds is null ? [] : bounds.ToArray();
        Confidence = confidence;
    }

    public string BarcodeType { get; }
    public string Value { get; }
    public int? PageNumber { get; }
    public IReadOnlyList<double> Bounds { get; }
    public decimal? Confidence { get; }
}

public sealed class NormalizedPageInfo
{
    public NormalizedPageInfo(int pageNumber, double? width, double? height)
    {
        PageNumber = pageNumber;
        Width = width;
        Height = height;
    }

    public int PageNumber { get; }
    public double? Width { get; }
    public double? Height { get; }
}
