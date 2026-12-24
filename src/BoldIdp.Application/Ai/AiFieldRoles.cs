using System.Text.RegularExpressions;
using BoldIdp.Application.Reviews.Workspace;
using BoldIdp.Application.SchemaPackages;
using BoldIdp.Domain;
using BoldIdp.Domain.SchemaPackages;

namespace BoldIdp.Application.Ai;

/// <summary>Whose data a field holds.</summary>
public enum AiParty { None = 0, Vendor, Customer, ShipTo }

/// <summary>What a table column holds, when its name says so.</summary>
public enum AiColumnRole { None = 0, ItemCode, Description, Quantity, UnitPrice, Amount }

/// <summary>
/// What a schema field means, read from its name and display name only, so the rules work for every schema that uses usual names.
/// A field with another name gets no extra rule. Pure.
/// </summary>
public static partial class AiFieldRoles
{
    public static AiParty Party(FieldDefinition field)
    {
        var words = Words(field);
        return VendorWords().IsMatch(words) ? AiParty.Vendor
            : ShipToWords().IsMatch(words) ? AiParty.ShipTo
            : CustomerWords().IsMatch(words) ? AiParty.Customer
            : AiParty.None;
    }

    public static bool IsAddress(FieldDefinition field)
    {
        var words = Words(field);
        return field.DataType == FieldDataType.String && AddressWord().IsMatch(words) && !words.Contains("mail", StringComparison.Ordinal);
    }

    public static bool IsTerms(FieldDefinition field) => field.DataType == FieldDataType.String && TermsWord().IsMatch(Words(field));

    public static AiColumnRole Column(FieldDefinition field)
    {
        var words = Words(field);
        var number = field.DataType is FieldDataType.Number or FieldDataType.Decimal or FieldDataType.Integer;
        if (!number) return CodeWords().IsMatch(words) ? AiColumnRole.ItemCode : words.Contains("description", StringComparison.Ordinal) ? AiColumnRole.Description : AiColumnRole.None;
        return QuantityWords().IsMatch(words) ? AiColumnRole.Quantity
            : PriceWords().IsMatch(words) ? AiColumnRole.UnitPrice
            : AmountWords().IsMatch(words) ? AiColumnRole.Amount
            : AiColumnRole.None;
    }

    /// <summary>One sentence for the AI about what belongs in a header field and what does not; empty when the name says nothing special.</summary>
    public static string Hint(FieldDefinition field)
    {
        if (IsTerms(field)) return "The payment conditions, such as a number of days. A due date is not a payment term.";
        var party = Party(field) switch
        {
            AiParty.Vendor => "The company that sells, never the customer who buys. A purchase order is issued by the buyer, an invoice by the company that sells.",
            AiParty.Customer => "The customer who buys or is billed: the company when one is named, not its contact person.",
            AiParty.ShipTo => "Only when the document names a delivery address.",
            _ => string.Empty,
        };
        return IsAddress(field)
            ? $"{party} The complete postal address without the name of the company or person: every line of it, joined with \", \", and the ID of its first line. Null when only a part is there.".Trim()
            : IsTax(field) ? "Only an amount labelled as tax, such as VAT or GST, never shipping or a discount."
            : party;
    }

    private static bool IsTax(FieldDefinition field) =>
        field.DataType is FieldDataType.Number or FieldDataType.Decimal or FieldDataType.String && TaxAmountWords().IsMatch(Words(field));

    public static string ColumnHint(FieldDefinition field) => Column(field) switch
    {
        AiColumnRole.ItemCode => "A product code printed for the item. The line number and the description are not codes.",
        AiColumnRole.Quantity => "How many. Never an amount of money.",
        AiColumnRole.UnitPrice => "The price of one unit. When the row shows one amount only, it is the total of the row: return null here.",
        AiColumnRole.Amount => "The total of the row.",
        _ => string.Empty,
    };

    /// <summary>The name and display name as lower case words: <c>BillToName</c> becomes <c>bill to name</c>.</summary>
    private static string Words(FieldDefinition field) =>
        WordStart().Replace($"{field.Name} {field.DisplayName}", " ").Replace('_', ' ').Replace('-', ' ').ToLowerInvariant();

    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])")] private static partial Regex WordStart();
    [GeneratedRegex(@"\b(vendor|supplier|seller|merchant)\b")] private static partial Regex VendorWords();
    [GeneratedRegex(@"\b(ship(ped|ping)? to|shipto|deliver(y|ed)? to|ship(ping)? address|delivery address|consignee)\b")] private static partial Regex ShipToWords();
    [GeneratedRegex(@"\b(bill(ed)? to|billto|billing|sold to|customer|client|buyer|purchaser)\b")] private static partial Regex CustomerWords();
    [GeneratedRegex(@"\b(tax|vat|gst) (amount|total)\b|\btotal (tax|vat|gst)\b")] private static partial Regex TaxAmountWords();
    [GeneratedRegex(@"\baddress\b")] private static partial Regex AddressWord();
    [GeneratedRegex(@"\bterms?\b")] private static partial Regex TermsWord();
    [GeneratedRegex(@"\b(sku|(item|product|part|article|material) (code|number|no|id))\b")] private static partial Regex CodeWords();
    [GeneratedRegex(@"\b(qty|quantity)\b")] private static partial Regex QuantityWords();
    [GeneratedRegex(@"\b(rate|price)\b")] private static partial Regex PriceWords();
    [GeneratedRegex(@"\b(amount|total|value)\b")] private static partial Regex AmountWords();
}

/// <summary>
/// Rejects an AI value that is in the document but does not belong in its field. When it is not clear, the value is rejected: an empty
/// field is better than a wrong one. The rules use only the field's meaning (<see cref="AiFieldRoles"/>), the labels printed in the
/// document and where the values are. Pure.
/// </summary>
public static partial class AiRoleChecks
{
    /// <summary>A header value found in the document. <paramref name="FromAi"/> is false for a value of the rules, which is only compared with.</summary>
    public sealed record Value(FieldDefinition Field, string Text, AiGrounded? Grounded, bool FromAi);

    /// <summary>The AI values that do not belong in their field, given all values of the document's header fields.</summary>
    public static IReadOnlySet<Value> Rejected(IReadOnlyList<Value> values, IReadOnlyList<AiTextEntry> entries)
    {
        var rejected = new HashSet<Value>(ReferenceEqualityComparer.Instance);
        foreach (var v in values.Where(v => v.FromAi && v.Grounded is not null))
        {
            var party = AiFieldRoles.Party(v.Field);
            if ((AiFieldRoles.IsTerms(v.Field) && (IsOnlyADate(v.Text) || Identifier().IsMatch(v.Text)))
                || (AiFieldRoles.IsAddress(v.Field) && !AiAddress.IsComplete(v.Grounded!, entries))
                || (party != AiParty.None && LabelAbove(v.Grounded!, entries) is { } label && !Fits(party, label)))
            {
                rejected.Add(v);
            }
        }

        foreach (var v in values.Where(v => v.FromAi && !rejected.Contains(v)))
        {
            var party = AiFieldRoles.Party(v.Field);
            if (party == AiParty.None) continue;
            var address = AiFieldRoles.IsAddress(v.Field);
            foreach (var other in values.Where(o => !ReferenceEquals(o, v) && !rejected.Contains(o) && AiFieldRoles.IsAddress(o.Field) == address))
            {
                var otherParty = AiFieldRoles.Party(other.Field);
                if (otherParty is AiParty.None || otherParty == party) continue;
                var (mine, theirs) = (Key(v.Text), Key(other.Text));
                if (mine.Length == 0 || theirs.Length == 0) continue;
                if ((address && mine != theirs && theirs.Contains(mine, StringComparison.Ordinal)) || (mine == theirs && !MayShare(party, other, entries)))
                {
                    rejected.Add(v);
                    break;
                }
            }
        }

        return rejected;
    }

    /// <summary>
    /// One text for two parties: the vendor is never the customer, so the side without a label in the document is wrong. Customer and
    /// delivery address may be the same when the document has a delivery label.
    /// </summary>
    private static bool MayShare(AiParty mine, Value other, IReadOnlyList<AiTextEntry> entries)
    {
        var customerIsNamed = HasLabel(AiParty.Customer, entries) || HasLabel(AiParty.ShipTo, entries);
        if (mine == AiParty.Vendor) return other.FromAi && !customerIsNamed;
        if (AiFieldRoles.Party(other.Field) == AiParty.Vendor) return other.FromAi && customerIsNamed;
        return mine != AiParty.ShipTo || HasLabel(AiParty.ShipTo, entries);
    }

    private static bool Fits(AiParty field, AiParty label) =>
        field == label || (field != AiParty.Vendor && label != AiParty.Vendor && field == AiParty.Customer);

    private static bool HasLabel(AiParty party, IReadOnlyList<AiTextEntry> entries) => entries.Any(e => Labels(e.Text).Any(l => l.Party == party));

    /// <summary>
    /// The party label that heads the block the value is in: on the same line before the value, or on a line just above it in the same
    /// column. Null when there is none, or when two labels are equally near.
    /// </summary>
    public static AiParty? LabelAbove(AiGrounded value, IReadOnlyList<AiTextEntry> entries)
    {
        var entry = value.Entry;
        var before = Labels(entry.Text).Where(l => l.Start + l.Length <= value.Start).ToList();
        if (before.Count > 0) return before[^1].Party;

        var index = -1;
        for (var i = 0; i < entries.Count; i++) if (ReferenceEquals(entries[i], entry)) { index = i; break; }
        const int MaxLines = 5;
        var lines = 0;
        for (var i = index - 1; i >= 0 && lines < MaxLines; i--, lines++)
        {
            var above = entries[i];
            if (above.PageNumber != entry.PageNumber || above.Id[0] != entry.Id[0]) break;
            if (value.Box is { } box && above.Box is not null && Math.Abs(box.Y - above.Box.Y) > MaxLines * 2 * Math.Max(box.Height, above.Box.Height)) break;
            if (InOtherColumn(above, entry))
            {
                lines--;
                continue;
            }

            var found = Labels(above.Text).Where(l => IsCell(above) || SameColumn(AiGrounding.BoxOf(above, l.Start, l.Length), value.Box)).Select(l => l.Party).Distinct().ToList();
            if (found.Count == 1) return found[0];
            if (found.Count > 1) return null;
        }

        return null;
    }

    /// <summary>True when one box is above the other: they overlap from left to right, or start at the same place. Also true when a box is not known.</summary>
    internal static bool SameColumn(AiBox? a, AiBox? b)
    {
        if (a is null || b is null) return true;
        var slack = Math.Max(a.Height, b.Height);
        return a.X < b.X + b.Width && b.X < a.X + a.Width || Math.Abs(a.X - b.X) <= slack;
    }

    internal static bool IsCell(AiTextEntry entry) => entry.Id[0] == 'T';

    /// <summary>Two table cells that are not in the same column of the same table. Boxes of cells can be wide and overlap, so the ID decides.</summary>
    internal static bool InOtherColumn(AiTextEntry a, AiTextEntry b)
    {
        if (!IsCell(a) || !IsCell(b)) return false;
        var (x, y) = (a.Id.Split('.'), b.Id.Split('.'));
        return x.Length != 3 || y.Length != 3 || x[0] != y[0] || x[2] != y[2];
    }

    private sealed record PartyLabel(AiParty Party, int Start, int Length);

    /// <summary>Printed labels only: "Bill To", "Customer:" and so on. A plain word such as "customer" inside a sentence is not a label.</summary>
    private static IEnumerable<PartyLabel> Labels(string text)
    {
        foreach (Match m in Label().Matches(text))
        {
            var party = m.Groups["ship"].Success ? AiParty.ShipTo : m.Groups["customer"].Success ? AiParty.Customer : AiParty.Vendor;
            yield return new PartyLabel(party, m.Index, m.Length);
        }
    }

    /// <summary>A payment term that is only a due date, with or without its label.</summary>
    public static bool IsOnlyADate(string value)
    {
        var rest = DueWords().Replace(value, " ").Trim(' ', ':', '-', '.', ',');
        return rest.Length == 0 || (BestValue.ParsesAs(rest, FieldDataType.Date) && !ValidationRuleEngine.TryNumber(rest, out _));
    }

    /// <summary>
    /// Rows with one amount each, given as unit price: when together they are a total of the document, they are the totals of the rows.
    /// </summary>
    public static void MoveLineTotals(IReadOnlyList<AiTableColumn> columns, IReadOnlyList<AiGrounded?[]> rows, IEnumerable<string?> headerValues)
    {
        var roles = columns.Select(c => AiFieldRoles.Column(c.Field)).ToList();
        int price = roles.IndexOf(AiColumnRole.UnitPrice), amount = roles.IndexOf(AiColumnRole.Amount);
        if (price < 0 || amount < 0 || rows.Count < 2 || rows.Any(r => r[amount] is not null)) return;
        var sum = 0m;
        foreach (var row in rows)
        {
            if (!ValidationRuleEngine.TryNumber(row[price]?.Value ?? string.Empty, out var n)) return;
            sum += n;
        }

        if (!headerValues.Any(v => ValidationRuleEngine.TryNumber(v ?? string.Empty, out var total) && total == sum)) return;
        foreach (var row in rows) (row[amount], row[price]) = (row[price], null);
    }

    /// <summary>
    /// Clears the cells of the rows' item code, description, quantity and unit price columns that hold something else. <paramref name="known"/> gives the
    /// rules' value of a cell the AI was not asked for, or null.
    /// </summary>
    public static int ClearWrongCells(IReadOnlyList<AiTableColumn> columns, IReadOnlyList<AiGrounded?[]> rows, Func<int, int, string?> known)
    {
        var at = new Dictionary<AiColumnRole, int>();
        for (var c = 0; c < columns.Count; c++) at.TryAdd(AiFieldRoles.Column(columns[c].Field), c);
        int Column(AiColumnRole role) => at.TryGetValue(role, out var c) ? c : -1;
        int code = Column(AiColumnRole.ItemCode), description = Column(AiColumnRole.Description), quantity = Column(AiColumnRole.Quantity),
            price = Column(AiColumnRole.UnitPrice), amount = Column(AiColumnRole.Amount);
        string? Text(int r, int c) => c < 0 ? null : known(r, c) ?? rows[r][c]?.Value;
        var cleared = 0;
        void Clear(int r, int c)
        {
            if (rows[r][c] is null) return;
            rows[r][c] = null;
            cleared++;
        }

        // A column that counts the rows is the line number, also when some of its numbers were read wrong.
        var countsRows = code >= 0 && Enumerable.Range(0, rows.Count).Count(r => int.TryParse(Text(r, code)?.Trim('.', ')', ' '), out var n) && n == r + 1) * 2 >= Math.Max(1, rows.Count);
        for (var r = 0; r < rows.Count; r++)
        {
            if (description >= 0 && Text(r, description) is { } words && !words.Any(char.IsLetter)) Clear(r, description);
            if (code >= 0 && (countsRows || (Text(r, code) is { } value && !IsCode(value, Text(r, description), Text(r, quantity))))) Clear(r, code);
            if (quantity >= 0 && Text(r, quantity) is { } q && (IsMoney(q)
                || ((SameNumber(q, Text(r, price)) || SameNumber(q, Text(r, amount))) && AiTableExtraction.RowMatches(q, Text(r, price), Text(r, amount)) != true))) Clear(r, quantity);
            // The same number as price and as total is right only for one unit; without a quantity that is not known.
            if (price >= 0 && SameNumber(Text(r, price), Text(r, amount), butNotOne: false)
                && !(ValidationRuleEngine.TryNumber(Text(r, quantity) ?? string.Empty, out var units) && units == 1m)) Clear(r, price);
        }

        return cleared;
    }

    /// <summary>A code is not the description, not an amount or quantity, and not a phrase.</summary>
    private static bool IsCode(string value, string? description, string? quantity)
    {
        var words = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        var hasDigit = value.Any(char.IsAsciiDigit);
        return !(words >= 3 || (words == 2 && !hasDigit)
            || (Key(value) is { Length: > 0 } key && key == Key(description ?? string.Empty))
            || IsMoney(value) || DecimalNumber().IsMatch(value.Trim())
            || (quantity is not null && value.Trim() == quantity.Trim() && value.Trim().Length < 3));
    }

    private static bool IsMoney(string value) => value.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.CurrencySymbol);

    /// <summary>Two numbers that are equal. With <paramref name="butNotOne"/>, 1 is left out: one unit at a price of 1 is usual.</summary>
    private static bool SameNumber(string? a, string? b, bool butNotOne = true) =>
        ValidationRuleEngine.TryNumber(a ?? string.Empty, out var x) && ValidationRuleEngine.TryNumber(b ?? string.Empty, out var y) && x == y && (!butNotOne || x != 1m);

    internal static string Key(string text) => new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    [GeneratedRegex(@"\b(?:(?<ship>(?:ship(?:ped|ping)?\s*to|deliver(?:y|ed)?\s*to|(?:shipping|delivery)\s+address)\b|consignee\s*:)|(?<customer>(?:bill(?:ed)?\s*to|billing\s+address|sold\s*to|invoice\s*to)\b|(?:customer|client|buyer|purchaser)(?:\s+name)?\s*:|^(?:customer|client|buyer|purchaser)$)|(?<vendor>(?:vendor|supplier|seller)(?:\s+name)?\s*:|^(?:vendor|supplier|seller|from)(?=$|\s+(?:ship|bill|sold|deliver))|from\s*:|(?:remit|pay|payable)\s*to\b))", RegexOptions.IgnoreCase)]
    private static partial Regex Label();

    [GeneratedRegex(@"\b(payment|invoice|due|date|by|on|before|pay)\b", RegexOptions.IgnoreCase)] private static partial Regex DueWords();
    /// <summary>A labelled number of something, such as "Order ID: 123".</summary>
    [GeneratedRegex(@"\b(id|no|number)\b\.?\s*[:#]", RegexOptions.IgnoreCase)] private static partial Regex Identifier();
    [GeneratedRegex(@"^\d+[.,]\d{1,2}$")] private static partial Regex DecimalNumber();
}

/// <summary>Postal addresses, which are often on several lines. Pure.</summary>
public static partial class AiAddress
{
    private const int MaxLines = 8;
    private const int MaxSkipped = 2;

    /// <summary>
    /// Finds an address in the document: in one line or cell as any value, otherwise line by line downwards in the same column. The value is
    /// the document's own text, its lines joined with ", ".
    /// </summary>
    public static AiGrounded? Find(string? value, string? sourceId, IReadOnlyList<AiTextEntry> entries)
    {
        if (AiGrounding.Find(value, sourceId, entries) is { } one) return one;
        var wanted = Tokens(value ?? string.Empty);
        if (wanted.Count < 2) return null;
        var cited = AiGrounding.Cited(sourceId, entries);
        if (cited is not null && Match(wanted, entries, IndexOf(entries, cited), AiGrounding.IsBare(sourceId) ? AiGrounding.Exact : AiGrounding.OtherLine) is { } atSource) return atSource;
        for (var i = 0; i < entries.Count; i++)
        {
            if (ReferenceEquals(entries[i], cited) || (cited is not null && entries[i].PageNumber != cited.PageNumber)) continue;
            if (Match(wanted, entries, i, AiGrounding.OtherLine) is { } elsewhere) return elsewhere;
        }

        return null;
    }

    private static AiGrounded? Match(IReadOnlyList<Token> wanted, IReadOnlyList<AiTextEntry> entries, int start, decimal score)
    {
        var first = entries[start];
        var parts = new List<Part>();
        int next = 0, skipped = 0, lines = 0;
        for (var i = start; i < entries.Count && lines < MaxLines && next < wanted.Count; i++)
        {
            var entry = entries[i];
            if (entry.PageNumber != first.PageNumber || entry.Id[0] != first.Id[0]) break;
            if (AiRoleChecks.InOtherColumn(entry, first)) continue;
            lines++;
            if (Longest(wanted, next, entry) is { } run && (parts.Count == 0 || AiRoleChecks.IsCell(entry) || AiRoleChecks.SameColumn(BoxOf(parts[0]), AiGrounding.BoxOf(entry, run.Start, run.Length))))
            {
                parts.Add(new Part(entry, run.Start, run.Length, next > 0 && wanted[next].AfterComma));
                next += run.Count;
                skipped = 0;
            }
            else if (parts.Count == 0 || ++skipped > MaxSkipped)
            {
                return null;
            }
        }

        if (next < wanted.Count) return null;
        var boxes = parts.Select(BoxOf).OfType<AiBox>().ToList();
        // Between two lines as the AI wrote it: a comma, or a space when a line only wraps.
        var text = parts[0].Entry.Text.Substring(parts[0].Start, parts[0].Length);
        for (var i = 1; i < parts.Count; i++) text += (parts[i].Comma ? ", " : " ") + parts[i].Entry.Text.Substring(parts[i].Start, parts[i].Length);
        return new AiGrounded(text, score, first, boxes.Count == parts.Count ? AiBox.Union(boxes) : first.Box)
        {
            Start = parts[0].Start,
            Last = parts[^1].Entry,
            End = parts[^1].Start + parts[^1].Length,
        };
    }

    private sealed record Part(AiTextEntry Entry, int Start, int Length, bool Comma);

    private static AiBox? BoxOf(Part part) => AiGrounding.BoxOf(part.Entry, part.Start, part.Length);

    /// <summary>The longest run of wanted words, from <paramref name="from"/> on, that stands in the entry.</summary>
    private static (int Start, int Length, int Count)? Longest(IReadOnlyList<Token> wanted, int from, AiTextEntry entry)
    {
        var tokens = Tokens(entry.Text);
        (int Start, int Length, int Count)? best = null;
        for (var t = 0; t < tokens.Count; t++)
        {
            var n = 0;
            while (t + n < tokens.Count && from + n < wanted.Count && tokens[t + n].Text == wanted[from + n].Text) n++;
            if (n > (best?.Count ?? 0)) best = (tokens[t].Start, tokens[t + n - 1].Start + tokens[t + n - 1].Length - tokens[t].Start, n);
        }

        return best;
    }

    /// <summary>
    /// A street or place, and at least one more part after it, not cut off: the line goes on with a comma, or the next line of the same
    /// column is the postal code line.
    /// </summary>
    public static bool IsComplete(AiGrounded address, IReadOnlyList<AiTextEntry> entries)
    {
        if (address.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Count(p => p.Any(char.IsLetterOrDigit)) < 2) return false;
        var last = address.Last ?? address.Entry;
        var end = address.End ?? address.Start + address.Value.Length;
        if (char.IsLetter(address.Value[^1]) && NextWord(last, end) is not null) return false;
        if (!char.IsAsciiDigit(address.Value[0]) && PreviousWord(address.Entry, address.Start) is { } previous && !IsHeading(address.Entry, previous)) return false;
        if (HasPostalCode().IsMatch(address.Value)) return true;

        var index = IndexOf(entries, last);
        var lines = 0;
        for (var i = index + 1; i < entries.Count && lines <= MaxSkipped; i++)
        {
            var below = entries[i];
            if (below.PageNumber != last.PageNumber || below.Id[0] != last.Id[0]) break;
            if (AiRoleChecks.InOtherColumn(below, last)) continue;
            lines++;
            if (address.Box is { } box && below.Box is { } b && b.Y - (box.Y + box.Height) > 2 * Math.Max(b.Height, 1)) break;
            if (PlaceLine().Match(ColumnText(below, address.Box)) is { Success: true }) return false;
        }

        return true;
    }

    /// <summary>The word right after <paramref name="end"/>, when it belongs to the same text and not to the next column.</summary>
    private static Token? NextWord(AiTextEntry entry, int end) =>
        Tokens(entry.Text).FirstOrDefault(t => t.Start >= end) is { } next && Close(entry, end - 1, next.Start) ? next : null;

    private static Token? PreviousWord(AiTextEntry entry, int start) =>
        Tokens(entry.Text).LastOrDefault(t => t.Start + t.Length <= start) is { } previous && Close(entry, previous.Start, start) ? previous : null;

    /// <summary>The text before the address is its heading ("Ship To", "Address:"), not a part of it.</summary>
    private static bool IsHeading(AiTextEntry entry, Token previous) =>
        previous.Text is "to" or "address" or "from" || entry.Text[(previous.Start + previous.Length)..].TrimStart().StartsWith(':');

    /// <summary>True when the words at the two positions stand less than two line heights apart. Without word places, a comma or one space decides.</summary>
    private static bool Close(AiTextEntry entry, int left, int right)
    {
        var a = entry.Words.LastOrDefault(w => w.Start <= left)?.Box;
        var b = entry.Words.LastOrDefault(w => w.Start <= right)?.Box;
        return a is null || b is null || b.X - (a.X + a.Width) < 2 * Math.Max(a.Height, b.Height);
    }

    /// <summary>The words of the entry under the box; the whole text when the places of its words are not known.</summary>
    private static string ColumnText(AiTextEntry entry, AiBox? box)
    {
        if (box is null || entry.Words.Count == 0) return entry.Text;
        var words = entry.Words.Where(w => AiRoleChecks.SameColumn(w.Box, box)).ToList();
        return words.Count == 0 ? string.Empty : entry.Text[words[0].Start..(words[^1].Start + words[^1].Length)];
    }

    private static int IndexOf(IReadOnlyList<AiTextEntry> entries, AiTextEntry entry)
    {
        for (var i = 0; i < entries.Count; i++) if (ReferenceEquals(entries[i], entry)) return i;
        return -1;
    }

    private sealed record Token(string Text, int Start, int Length, bool AfterComma);

    private static IReadOnlyList<Token> Tokens(string text) =>
        Word().Matches(text).Select(m => new Token(m.Value.ToLowerInvariant(), m.Index, m.Length, text[..m.Index].TrimEnd().EndsWith(','))).ToList();

    [GeneratedRegex(@"[\p{L}\p{N}]+")] private static partial Regex Word();
    [GeneratedRegex(@"[\p{L},.]\s*(?:\d{4,6}(?:-\d{4})?|[A-Z]{1,2}\d[A-Z\d]?\s?\d[A-Z]{2}|[A-Z]\d[A-Z]\s?\d[A-Z]\d)(?:,?\s*[\p{L}. ]+)?$")] private static partial Regex HasPostalCode();
    /// <summary>A line that is only a place with a postal code, such as "Springfield, IL 62701" or "560001 Bengaluru".</summary>
    [GeneratedRegex(@"^\s*(?:[\p{L}][\p{L} .'-]*,?\s+(?:[A-Z]{2,3},?\s+)?(?:\d{4,6}(?:-\d{4})?|[A-Z]{1,2}\d[A-Z\d]?\s?\d[A-Z]{2}|[A-Z]\d[A-Z]\s?\d[A-Z]\d)|\d{4,6}\s+[\p{L}][\p{L} .'-]*)\s*,?\s*(?:[\p{L} ]+)?$")] private static partial Regex PlaceLine();
}
