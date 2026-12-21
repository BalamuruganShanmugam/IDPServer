namespace BoldIdp.Application.Extraction;

/// <summary>
/// Splits a line that holds two or more "Label: value" pairs side by side. On a scanned W-2 (04_w2_form.png) the boxes "SSN: 456-78-9123" and
/// "Employer: TechCore Solutions" are on one line, the extractor returned them as one line of text, and the SSN field got
/// "456-78-9123 Employer: TechCore Solutions".
/// <para>
/// A later label is a word that starts with a capital letter, ends right before a colon that is followed by a space, and comes after some value
/// text of the pair before it. A second word is taken into the label only when the last one is a word that needs one ("Transaction ID",
/// "Payment Method", "Employer Name"). Colons inside a value ("2:45 PM", "https://...") are not labels, and a lower-case word ("Ship to:") is
/// never split off. A line with one pair comes back as it was. Pure.
/// </para>
/// </summary>
internal static class InlinePairSplitter
{
    /// <summary>
    /// Last words that are never a label on their own ("Transaction ID", "Payment Method"): the word before them is part of the label.
    /// Words that also stand alone as a label (Date, Total, Address, Name, ...) are not here, so the end of a value such as "Robert John Mitchell"
    /// is never pulled into the next label; their two-word forms are found through <see cref="Modifiers"/>.
    /// </summary>
    private static readonly HashSet<string> HeadNouns = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "no", "no.", "number", "#", "method", "type", "code",
    };

    /// <summary>First words of two-word labels; they belong to the label whatever its last word ("Closing Balance", "Billing Address").</summary>
    private static readonly HashSet<string> Modifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        "opening", "closing", "beginning", "ending", "starting", "previous", "current", "available", "billing", "shipping", "mailing", "email",
        "home", "work", "mobile", "account", "routing", "payment", "transaction", "invoice", "order", "purchase", "due", "tax", "sub", "net",
        "gross", "unit", "employer", "employee", "customer", "policy", "claim", "member", "patient", "tracking", "postal", "zip", "first", "last",
        "middle", "given", "credit", "debit", "total", "statement", "issue", "expiry", "expiration", "effective", "reference", "card", "birth",
        "delivery", "ship", "bill", "service", "start", "end", "amount", "grand",
    };

    /// <summary>Small words inside a label ("Date of Birth", "Place of Issue").</summary>
    private static readonly HashSet<string> Connectors = new(StringComparer.Ordinal) { "of", "to", "for", "on" };

    public static IReadOnlyList<string> Split(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var text = line.Trim();
        var first = LabelColon(text, 0);
        if (first < 0)
        {
            return [text];
        }

        var segments = new List<string>();
        var segmentStart = 0;
        var valueStart = first + 1;
        var search = first + 1;
        while (true)
        {
            var colon = LabelColon(text, search);
            if (colon < 0)
            {
                break;
            }

            search = colon + 1;
            // A label with nothing after it ("PO-2024-56789 BILL TO:") is a heading glued on from the box beside; the field reader strips it.
            if (string.IsNullOrWhiteSpace(text[(colon + 1)..]))
            {
                break;
            }

            var labelStart = LabelStart(text, colon);
            // A label with no value before the next label ("Tenant Signature: Date: 05/16/2023", the signature being handwritten) is split off too:
            // it is dropped as a pair of its own, and the next label keeps only its own value.
            // Only when what follows the next label is a number or date: "Subject: Re: Invoice 1234" is one pair.
            if (labelStart < 0 || (string.IsNullOrWhiteSpace(text[valueStart..labelStart]) && !char.IsDigit(text[(colon + 1)..].TrimStart()[0])))
            {
                continue;
            }

            segments.Add(text[segmentStart..labelStart].Trim().TrimEnd('~', '|', '_').TrimEnd());
            segmentStart = labelStart;
            valueStart = colon + 1;
        }

        segments.Add(text[segmentStart..].Trim());
        return segments;
    }

    /// <summary>The next colon at or after <paramref name="from"/> that ends a label: a letter (or '#', '.') before it, a space or the line end after it.</summary>
    private static int LabelColon(string text, int from)
    {
        for (var i = from; i < text.Length; i++)
        {
            if (text[i] != ':' || i == 0)
            {
                continue;
            }

            var before = text[i - 1];
            var after = i + 1 < text.Length ? text[i + 1] : ' ';
            if ((char.IsLetter(before) || before is '#' or '.') && char.IsWhiteSpace(after))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Where the label ending at <paramref name="colon"/> starts, or -1 when the word before the colon is not a label word. The label is that word,
    /// with the word before it when either of them says so (see <see cref="HeadNouns"/> and <see cref="Modifiers"/>), and with
    /// "Date of" before "Birth". A name such as "Robert John Mitchell" before "Address:" is not taken into the label.
    /// </summary>
    private static int LabelStart(string text, int colon)
    {
        var (start, word) = WordBefore(text, colon);
        if (start <= 0 || !IsLabelWord(word))
        {
            return -1;
        }

        var (previousStart, previous) = WordBefore(text, start);
        // A mark the engine read from a line or border before the label ("~End Date:") is not part of it.
        var mark = previous.Length - previous.TrimStart('~', '|', '_').Length;
        if (mark > 0 && previous.Length > mark)
        {
            previousStart += mark;
            previous = previous[mark..];
        }

        if (previousStart > 0 && previous.Length > 0 && Connectors.Contains(previous))
        {
            var (firstStart, first) = WordBefore(text, previousStart);
            return firstStart > 0 && IsLabelWord(first) && first.All(char.IsLetter) ? firstStart : start;
        }

        if (previousStart > 0 && IsLabelWord(previous) && previous.All(char.IsLetter) && (HeadNouns.Contains(word) || Modifiers.Contains(previous)))
        {
            return previousStart;
        }

        return start;
    }

    private static bool IsLabelWord(string word) =>
        word.Length > 0 && char.IsUpper(word[0]) && word.All(c => char.IsLetter(c) || c is '#' or '.' or '-' or '/' or '&');

    private static (int Start, string Word) WordBefore(string text, int end)
    {
        var e = end;
        while (e > 0 && char.IsWhiteSpace(text[e - 1]))
        {
            e--;
        }

        var s = e;
        while (s > 0 && !char.IsWhiteSpace(text[s - 1]))
        {
            s--;
        }

        return (s, text[s..e]);
    }
}
