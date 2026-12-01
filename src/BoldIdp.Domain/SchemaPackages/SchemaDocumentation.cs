using System.Text;
using System.Text.Json.Serialization;

namespace BoldIdp.Domain.SchemaPackages;

public enum DocumentationSection
{
    BusinessDescription = 0,
    SchemaDescription,
    FieldNotes,
    VersionNotes,
    ErpNotes,
    MigrationNotes,
    KnownIssues
}

public sealed record DocumentationSectionMetadata(DateTimeOffset LastModified, string LastModifiedBy);

/// <summary>
/// Package documentation (README.md, FR-7H). All seven sections always exist and may be empty.
/// Every section is inert text: it is never executed, interpreted or rendered by the server,
/// and clients must not render it as executable content. Line endings are normalised to "\n" and
/// surrounding blank lines are trimmed, so markdown round-trips are stable.
/// </summary>
public sealed record SchemaDocumentation
{
    private static readonly (DocumentationSection Section, string Heading, int MaxLength)[] Sections =
    [
        (DocumentationSection.BusinessDescription, "Business Description", 2000),
        (DocumentationSection.SchemaDescription, "Schema Description", 2000),
        (DocumentationSection.FieldNotes, "Field Notes", 5000),
        (DocumentationSection.VersionNotes, "Version Notes", 1000),
        (DocumentationSection.ErpNotes, "ERP Notes", 2000),
        (DocumentationSection.MigrationNotes, "Migration Notes", 2000),
        (DocumentationSection.KnownIssues, "Known Issues", 2000)
    ];

    [JsonConstructor]
    public SchemaDocumentation(
        string businessDescription = "",
        string schemaDescription = "",
        string fieldNotes = "",
        string versionNotes = "",
        string erpNotes = "",
        string migrationNotes = "",
        string knownIssues = "",
        IReadOnlyDictionary<string, DocumentationSectionMetadata>? sectionMetadata = null)
    {
        BusinessDescription = Normalize(businessDescription, nameof(businessDescription));
        SchemaDescription = Normalize(schemaDescription, nameof(schemaDescription));
        FieldNotes = Normalize(fieldNotes, nameof(fieldNotes));
        VersionNotes = Normalize(versionNotes, nameof(versionNotes));
        ErpNotes = Normalize(erpNotes, nameof(erpNotes));
        MigrationNotes = Normalize(migrationNotes, nameof(migrationNotes));
        KnownIssues = Normalize(knownIssues, nameof(knownIssues));
        SectionMetadata = NormalizeMetadata(sectionMetadata);
    }

    public string BusinessDescription { get; }
    public string SchemaDescription { get; }
    public string FieldNotes { get; }
    public string VersionNotes { get; }
    public string ErpNotes { get; }
    public string MigrationNotes { get; }
    public string KnownIssues { get; }
    public IReadOnlyDictionary<string, DocumentationSectionMetadata> SectionMetadata { get; }

    // The generated record equality would compare SectionMetadata by reference, so equal documents would never be equal.
    public bool Equals(SchemaDocumentation? other) =>
        other is not null
        && BusinessDescription == other.BusinessDescription && SchemaDescription == other.SchemaDescription
        && FieldNotes == other.FieldNotes && VersionNotes == other.VersionNotes && ErpNotes == other.ErpNotes
        && MigrationNotes == other.MigrationNotes && KnownIssues == other.KnownIssues
        && SectionMetadata.Count == other.SectionMetadata.Count
        && SectionMetadata.All(kv => other.SectionMetadata.TryGetValue(kv.Key, out var v) && v == kv.Value);

    public override int GetHashCode() => HashCode.Combine(
        BusinessDescription, SchemaDescription, FieldNotes, VersionNotes, ErpNotes, MigrationNotes, KnownIssues, SectionMetadata.Count);

    public static IReadOnlyList<string> SectionKeys =>
        Sections.Select(x => Key(x.Section)).ToArray();

    /// <summary>Writes the seven sections as "## Heading" blocks, in fixed order.</summary>
    public string ToMarkdown()
    {
        var values = Values();
        var sb = new StringBuilder();
        for (var i = 0; i < Sections.Length; i++)
        {
            if (i > 0) sb.Append('\n');
            sb.Append("## ").Append(Sections[i].Heading).Append('\n');
            if (values[i].Length > 0) sb.Append('\n').Append(values[i]).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// Reads markdown written by <see cref="ToMarkdown"/>. Missing sections become empty; text before the
    /// first known heading is ignored; lines under other headings stay in the current section.
    /// </summary>
    public static SchemaDocumentation FromMarkdown(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var buffers = Sections.Select(_ => new List<string>()).ToArray();
        var current = -1;
        foreach (var line in markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var index = HeadingIndex(line);
            if (index >= 0) { current = index; continue; }
            if (current >= 0) buffers[current].Add(line);
        }

        var text = buffers.Select(b => string.Join('\n', b)).ToArray();
        return new SchemaDocumentation(text[0], text[1], text[2], text[3], text[4], text[5], text[6]);
    }

    public string GetSection(DocumentationSection section) => section switch
    {
        DocumentationSection.BusinessDescription => BusinessDescription,
        DocumentationSection.SchemaDescription => SchemaDescription,
        DocumentationSection.FieldNotes => FieldNotes,
        DocumentationSection.VersionNotes => VersionNotes,
        DocumentationSection.ErpNotes => ErpNotes,
        DocumentationSection.MigrationNotes => MigrationNotes,
        DocumentationSection.KnownIssues => KnownIssues,
        _ => throw new ArgumentOutOfRangeException(nameof(section))
    };

    public SchemaDocumentation WithSection(DocumentationSection section, string content, DateTimeOffset modifiedAt, string modifiedBy)
    {
        var normalizedBy = string.IsNullOrWhiteSpace(modifiedBy) ? "unknown" : modifiedBy.Trim();
        var metadata = SectionMetadata.ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
        metadata[Key(section)] = new DocumentationSectionMetadata(modifiedAt, normalizedBy);

        return section switch
        {
            DocumentationSection.BusinessDescription => new SchemaDocumentation(content, SchemaDescription, FieldNotes, VersionNotes, ErpNotes, MigrationNotes, KnownIssues, metadata),
            DocumentationSection.SchemaDescription => new SchemaDocumentation(BusinessDescription, content, FieldNotes, VersionNotes, ErpNotes, MigrationNotes, KnownIssues, metadata),
            DocumentationSection.FieldNotes => new SchemaDocumentation(BusinessDescription, SchemaDescription, content, VersionNotes, ErpNotes, MigrationNotes, KnownIssues, metadata),
            DocumentationSection.VersionNotes => new SchemaDocumentation(BusinessDescription, SchemaDescription, FieldNotes, content, ErpNotes, MigrationNotes, KnownIssues, metadata),
            DocumentationSection.ErpNotes => new SchemaDocumentation(BusinessDescription, SchemaDescription, FieldNotes, VersionNotes, content, MigrationNotes, KnownIssues, metadata),
            DocumentationSection.MigrationNotes => new SchemaDocumentation(BusinessDescription, SchemaDescription, FieldNotes, VersionNotes, ErpNotes, content, KnownIssues, metadata),
            DocumentationSection.KnownIssues => new SchemaDocumentation(BusinessDescription, SchemaDescription, FieldNotes, VersionNotes, ErpNotes, MigrationNotes, content, metadata),
            _ => throw new ArgumentOutOfRangeException(nameof(section))
        };
    }

    public SchemaDocumentation StampAllSections(DateTimeOffset modifiedAt, string modifiedBy)
    {
        var metadata = new Dictionary<string, DocumentationSectionMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in Sections)
            metadata[Key(section.Section)] = new DocumentationSectionMetadata(modifiedAt, string.IsNullOrWhiteSpace(modifiedBy) ? "unknown" : modifiedBy.Trim());

        return new SchemaDocumentation(BusinessDescription, SchemaDescription, FieldNotes, VersionNotes, ErpNotes, MigrationNotes, KnownIssues, metadata);
    }

    public static bool TryParseSection(string section, out DocumentationSection value)
    {
        var key = (section ?? string.Empty).Trim();
        foreach (var item in Sections)
        {
            if (string.Equals(key, Key(item.Section), StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, item.Heading, StringComparison.OrdinalIgnoreCase))
            {
                value = item.Section;
                return true;
            }
        }

        value = default;
        return false;
    }

    public static string Key(DocumentationSection section) => section switch
    {
        DocumentationSection.BusinessDescription => "business-description",
        DocumentationSection.SchemaDescription => "schema-description",
        DocumentationSection.FieldNotes => "field-notes",
        DocumentationSection.VersionNotes => "version-notes",
        DocumentationSection.ErpNotes => "erp-notes",
        DocumentationSection.MigrationNotes => "migration-notes",
        DocumentationSection.KnownIssues => "known-issues",
        _ => throw new ArgumentOutOfRangeException(nameof(section))
    };

    public static string Heading(DocumentationSection section) => Sections.First(x => x.Section == section).Heading;

    public static int MaxLength(DocumentationSection section) => Sections.First(x => x.Section == section).MaxLength;

    public IReadOnlyList<string> CheckValidationErrors()
    {
        var errors = new List<string>();
        foreach (var item in Sections)
        {
            var content = GetSection(item.Section);
            if (content.Length > item.MaxLength)
                errors.Add($"Section '{item.Heading}' is limited to {item.MaxLength} characters.");
        }

        foreach (var (section, meta) in SectionMetadata)
        {
            if (!TryParseSection(section, out _))
                errors.Add($"Unknown documentation section metadata key '{section}'.");
            if (string.IsNullOrWhiteSpace(meta.LastModifiedBy))
                errors.Add($"Section metadata '{section}' requires LastModifiedBy.");
        }

        return errors;
    }

    private string[] Values() => [BusinessDescription, SchemaDescription, FieldNotes, VersionNotes, ErpNotes, MigrationNotes, KnownIssues];

    private static int HeadingIndex(string line)
    {
        if (!line.StartsWith("## ", StringComparison.Ordinal)) return -1;
        var name = line[3..].TrimEnd();
        return Array.FindIndex(Sections, h => string.Equals(h.Heading, name, StringComparison.OrdinalIgnoreCase));
    }

    private static string Normalize(string? value, string parameter)
    {
        ArgumentNullException.ThrowIfNull(value, parameter);
        var text = value.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');
        if (text.Split('\n').Any(l => HeadingIndex(l) >= 0))
            throw new ArgumentException("A section must not contain a line that is a section heading.", parameter);
        return text;
    }

    private static IReadOnlyDictionary<string, DocumentationSectionMetadata> NormalizeMetadata(IReadOnlyDictionary<string, DocumentationSectionMetadata>? metadata)
    {
        if (metadata is null || metadata.Count == 0)
            return new Dictionary<string, DocumentationSectionMetadata>(StringComparer.OrdinalIgnoreCase);

        var normalized = new Dictionary<string, DocumentationSectionMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in metadata)
        {
            if (TryParseSection(key, out var section))
                normalized[Key(section)] = value;
            else
                normalized[key] = value;
        }

        return normalized;
    }
}
