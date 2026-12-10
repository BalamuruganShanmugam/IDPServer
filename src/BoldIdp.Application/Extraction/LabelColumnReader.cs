namespace BoldIdp.Application.Extraction;

/// <summary>
/// Pairs a column of labels with the column of values printed beside it. On a passport or ID card the labels ("Surname:", "Given Names:",
/// ... "Height:") and the values ("MITCHELL", "ROBERT JOHN", ... "1.78 M") are two separate columns, and the extractor returns the text column
/// by column: every label first, then every value. Read line by line that gives one wrong pair (the last label with the first value) and
/// loses the rest.
/// <para>
/// A label column is two or more consecutive lines that are only a label ending in a colon. The last label may already carry the first value on
/// its line ("Height: MITCHELL"). The value lines that follow (lines without a colon; stray marks such as "F [" are skipped) are paired with the labels in order, but only when there is exactly one value per label: anything else is left to the normal
/// line reading rather than guessed.
/// </para>
/// <para>
/// A single label on its own line takes the lines below it as its value ("BILL TO:" over "Acme Corporation", "456 Business Blvd",
/// "New York, NY 10001"): up to <see cref="MaxBlockLines"/> lines, joined with ", ", stopping at a line with a colon, another label, a total
/// line or the start of an item table. Pure.
/// </para>
/// </summary>
internal static class LabelColumnReader
{
    /// <summary>One label paired with its value, and every line index the pairing used (labels, values and skipped marks).</summary>
    public sealed record Result(IReadOnlyList<(string Label, string Value)> Pairs, IReadOnlySet<int> ConsumedLines);

    private const int MaxLabelLength = 40;

    /// <summary>Most lines a single label's value can span (a name and a three-line address).</summary>
    private const int MaxBlockLines = 4;

    public static Result Read(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var pairs = new List<(string Label, string Value)>();
        var consumed = new HashSet<int>();
        var i = 0;
        while (i < lines.Count)
        {
            if (!IsBareLabel(lines[i]))
            {
                i++;
                continue;
            }

            var labels = new List<string>();
            var used = new List<int>();
            var j = i;
            while (j < lines.Count && IsBareLabel(lines[j]))
            {
                labels.Add(lines[j].Trim().TrimEnd(':').Trim());
                used.Add(j);
                j++;
            }

            // Where the bare labels end: if this column cannot be paired, reading resumes here, so a shorter tail of the same column is never
            // paired with the wrong values.
            var labelRunEnd = j;
            if (labels.Count == 1 && (j >= lines.Count || SplitInlinePair(lines[j]) is null))
            {
                var block = new List<string>();
                var blockUsed = new List<int> { i };
                var k = j;
                while (k < lines.Count && block.Count < MaxBlockLines && EndsBlock(lines, k) is false)
                {
                    if (!IsStrayMark(lines[k]))
                    {
                        block.Add(lines[k].Trim());
                    }

                    blockUsed.Add(k);
                    k++;
                }

                if (block.Count > 0)
                {
                    pairs.Add((labels[0], string.Join(", ", block)));
                    consumed.UnionWith(blockUsed);
                    i = k;
                }
                else
                {
                    i = labelRunEnd;
                }

                continue;
            }

            var values = new List<string>();
            if (j < lines.Count && SplitInlinePair(lines[j]) is { } inline)
            {
                labels.Add(inline.Label);
                values.Add(inline.Value);
                used.Add(j);
                j++;
            }

            while (j < lines.Count && values.Count < labels.Count && !lines[j].Contains(':'))
            {
                if (!IsStrayMark(lines[j]))
                {
                    values.Add(lines[j].Trim());
                }

                used.Add(j);
                j++;
            }

            if (labels.Count >= 2 && values.Count == labels.Count)
            {
                pairs.AddRange(labels.Zip(values));
                consumed.UnionWith(used);
                i = j;
            }
            else
            {
                i = labelRunEnd;
            }
        }

        return new Result(pairs, consumed);
    }

    /// <summary>The block below a single label ends at a line with a colon, another label, a total line or an item table.</summary>
    private static bool EndsBlock(IReadOnlyList<string> lines, int index)
    {
        var text = lines[index].Trim();
        return text.Length == 0 || text.Contains(':') || LayoutTableReader.FooterLabel.IsMatch(text) || TextTableReader.StartsTable(lines, index);
    }

    /// <summary>
    /// A mark the scanner picked up from a photo or border ("F [", "|"): fewer than two letters or digits together with other symbols.
    /// A real one-character value ("F", "M") is not a mark.
    /// </summary>
    private static bool IsStrayMark(string line)
    {
        var text = line.Trim();
        return text.Count(char.IsLetterOrDigit) < 2 && text.Any(c => !char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c));
    }

    /// <summary>"Surname:" alone: one colon, at the end, with a short label containing a letter before it.</summary>
    private static bool IsBareLabel(string line)
    {
        var text = line.Trim();
        if (text.Length < 2 || !text.EndsWith(':') || text.Count(c => c == ':') != 1)
        {
            return false;
        }

        var label = text[..^1].Trim();
        return label.Length is > 0 and <= MaxLabelLength && label.Any(char.IsLetter);
    }

    /// <summary>"Height: MITCHELL": the last label of the column with the first value glued on; one colon, text on both sides.</summary>
    private static (string Label, string Value)? SplitInlinePair(string line)
    {
        var text = line.Trim();
        var colon = text.IndexOf(':');
        if (colon <= 0 || colon >= text.Length - 1 || text.IndexOf(':', colon + 1) >= 0)
        {
            return null;
        }

        var label = text[..colon].Trim();
        var value = text[(colon + 1)..].Trim();
        return label.Length is > 0 and <= MaxLabelLength && label.Any(char.IsLetter) && value.Length > 0 ? (label, value) : null;
    }
}
