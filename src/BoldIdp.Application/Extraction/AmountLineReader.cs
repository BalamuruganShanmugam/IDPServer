using System.Text.RegularExpressions;

namespace BoldIdp.Application.Extraction;

/// <summary>
/// Reads "label  amount" lines that have no colon, as printed on receipts: "Blueberry Muffin   $3.50", "Subtotal   $19.20". A scanned receipt
/// (05_receipt.png) gave no field for its items because every reader before this one needs a colon, a header row or a Table object.
/// <para>
/// Two shapes are read:
/// <list type="bullet">
/// <item>one line holding the label and, at its end, one amount;</item>
/// <item>a column of two or more labels followed by a column of exactly as many amounts, as the extractor returns a name column and a price
/// column printed far apart (in the same block, or the price block right after the name block). The labels are paired with the amounts in order,
/// and only when the counts are equal: anything else is left alone rather than guessed.</item>
/// </list>
/// An amount carries a currency sign or two decimals ("$3.50", "3.50"), so a zip code or a reference number is never read as one. A label has
/// a letter, no colon and no currency sign, and does not end in a number ("Widget 2 $5.00" is a table row, not a pair). Pure.
/// </para>
/// </summary>
internal static class AmountLineReader
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(100);

    private const string AmountPattern = @"\(?-?(?:[$€£₹¥]\s?-?\d[\d,]*(?:\.\d+)?|\d[\d,]*\.\d{2})\)?";

    private static readonly Regex AmountOnly = new("^" + AmountPattern + "$", RegexOptions.CultureInvariant, Timeout);

    private static readonly Regex LabelThenAmount = new(@"^(?<label>.+?)\s+(?<amount>" + AmountPattern + ")$", RegexOptions.CultureInvariant, Timeout);

    private const int MaxLabelLength = 50;

    /// <summary>One pair: the label, the amount and the index of the line the amount came from.</summary>
    public sealed record Pair(string Label, string Amount, int Line);

    /// <param name="lines">The page's body lines in reading order.</param>
    /// <param name="blockOf">For each line, the text block it came from: a label column never runs across blocks.</param>
    /// <param name="skip">Lines already read by another reader (item-table rows).</param>
    public static IReadOnlyList<Pair> Read(IReadOnlyList<string> lines, IReadOnlyList<int> blockOf, IReadOnlySet<int> skip)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(blockOf);
        ArgumentNullException.ThrowIfNull(skip);
        var pairs = new List<Pair>();
        var i = 0;
        while (i < lines.Count)
        {
            if (skip.Contains(i))
            {
                i++;
                continue;
            }

            var line = lines[i].Trim();
            var inline = LabelThenAmount.Match(line);
            if (inline.Success && IsLabel(inline.Groups["label"].Value))
            {
                pairs.Add(new Pair(inline.Groups["label"].Value.Trim(), inline.Groups["amount"].Value, i));
                i++;
                continue;
            }

            if (!IsLabel(line))
            {
                i++;
                continue;
            }

            // A column of labels inside one block, then the same number of amounts.
            var labels = new List<int>();
            var j = i;
            while (j < lines.Count && !skip.Contains(j) && blockOf[j] == blockOf[i] && IsLabel(lines[j].Trim()))
            {
                labels.Add(j);
                j++;
            }

            var amounts = new List<int>();
            while (j < lines.Count && !skip.Contains(j) && amounts.Count < labels.Count && AmountOnly.IsMatch(lines[j].Trim())
                   && (amounts.Count == 0 || blockOf[j] == blockOf[amounts[0]]))
            {
                amounts.Add(j);
                j++;
            }

            var amountsEnd = j < lines.Count && !skip.Contains(j) && AmountOnly.IsMatch(lines[j].Trim()) && amounts.Count > 0 && blockOf[j] == blockOf[amounts[0]]
                ? -1
                : j;
            if (labels.Count >= 2 && amounts.Count == labels.Count && amountsEnd >= 0)
            {
                for (var k = 0; k < labels.Count; k++)
                {
                    pairs.Add(new Pair(lines[labels[k]].Trim(), lines[amounts[k]].Trim(), amounts[k]));
                }

                i = j;
                continue;
            }

            i = labels.Count > 0 ? labels[^1] + 1 : i + 1;
        }

        return pairs;
    }

    private static bool IsLabel(string text)
    {
        text = text.Trim();
        if (text.Length is 0 or > MaxLabelLength || text.Contains(':') || !text.Any(char.IsLetter) || text.IndexOfAny(['$', '€', '£', '₹', '¥']) >= 0)
        {
            return false;
        }

        var last = text.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1];
        return last.Any(char.IsLetter) || last.EndsWith(')');
    }
}
