using System.Text.RegularExpressions;
using BoldIdp.Domain.Ai;

namespace BoldIdp.Application.Ai;

/// <summary>Which values to mask before text is sent to AI (requirements FR-7).</summary>
public sealed record AiMaskingPolicy(AiMaskingMode Mode, IReadOnlySet<string> Categories, bool KeepLastFour)
{
    public static AiMaskingPolicy Off { get; } = new(AiMaskingMode.Off, new HashSet<string>(), false);

    public bool IsOn => Mode != AiMaskingMode.Off;

    public bool Covers(string category) => Mode == AiMaskingMode.All || (Mode == AiMaskingMode.Selected && Categories.Contains(category));

    public static AiMaskingPolicy From(TenantAiSettings? settings) =>
        settings is null || settings.MaskingMode == AiMaskingMode.Off
            ? Off
            : new AiMaskingPolicy(settings.MaskingMode, settings.MaskingCategories.ToHashSet(StringComparer.Ordinal), settings.KeepLastFourDigits);
}

/// <summary>
/// The placeholders of one request and the real values behind them. Values never leave the server: the LLM sees
/// <c>[ACCOUNT_NUMBER#3: 12 digits]</c>, and any placeholder in its answer is put back to the real value here, before grounding.
/// The same value always gets the same placeholder.
/// </summary>
public sealed class AiMask
{
    private static readonly Regex Placeholder = new(@"\[([A-Z_]+)#(\d+)(?::[^\]\r\n]*)?\]", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private readonly Dictionary<string, string> _originals = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Label, string Value), string> _keys = new();
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

    /// <summary>How many different values were masked.</summary>
    public int Count => _originals.Count;

    internal string PlaceholderFor(string label, string value, string shape)
    {
        if (!_keys.TryGetValue((label, value), out var key))
        {
            var n = _counts.TryGetValue(label, out var c) ? c + 1 : 1;
            _counts[label] = n;
            key = $"{label}#{n}";
            _keys[(label, value)] = key;
            _originals[key] = value;
        }

        return $"[{key}: {shape}]";
    }

    /// <summary>Puts the real values back in place of every known placeholder (with or without its shape text).</summary>
    public string? Unmask(string? text) =>
        text is null || _originals.Count == 0
            ? text
            : Placeholder.Replace(text, m => _originals.TryGetValue($"{m.Groups[1].Value}#{m.Groups[2].Value}", out var original) ? original : m.Value);
}

/// <summary>
/// Local detection of sensitive values (requirements FR-7), so they can be replaced before any text is sent to AI:
/// card numbers (Luhn), IBAN (mod 97), account numbers (next to an account label), IFSC, SWIFT/BIC (next to a SWIFT or BIC label),
/// Aadhaar (Verhoeff), PAN, SSN, email, phone (with a leading + or next to a phone label, or an Indian mobile number), and the values
/// of schema fields marked Sensitive. Checksums keep invoice numbers and amounts from being masked by mistake. Pure.
/// </summary>
public static class AiMasking
{
    public sealed record Found(int Start, int Length, string Category);

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(100);
    private static Regex R(string pattern, RegexOptions extra = RegexOptions.None) => new(pattern, RegexOptions.CultureInvariant | extra, Timeout);

    private static readonly Regex EmailPattern = R(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}");
    private static readonly Regex IbanPattern = R(@"\b[A-Z]{2}\d{2}(?: ?[A-Z0-9]){11,30}\b");
    private static readonly Regex CardPattern = R(@"(?<![\d-])(?:\d[ -]?){12,18}\d(?![\d-])");
    private static readonly Regex AadhaarPattern = R(@"(?<!\d)[2-9]\d{3}[ -]?\d{4}[ -]?\d{4}(?!\d)");
    private static readonly Regex SsnPattern = R(@"(?<!\d)(?!000|666|9\d\d)\d{3}-(?!00)\d{2}-(?!0000)\d{4}(?!\d)");
    private static readonly Regex PanPattern = R(@"\b[A-Z]{3}[ABCFGHLJPT][A-Z]\d{4}[A-Z]\b");
    private static readonly Regex IfscPattern = R(@"\b[A-Z]{4}0[A-Z0-9]{6}\b");
    private static readonly Regex SwiftPattern = R(@"\b[A-Z]{4}[A-Z]{2}[A-Z0-9]{2}(?:[A-Z0-9]{3})?\b");
    private static readonly Regex SwiftLabel = R(@"\b(swift|bic)\b", RegexOptions.IgnoreCase);
    private static readonly Regex AccountPattern = R(@"(?<!\d)\d{9,18}(?!\d)");
    private static readonly Regex AccountLabel = R(@"(\ba/c\b|\bacct\b|\baccount\b|\bac no\b)", RegexOptions.IgnoreCase);
    private static readonly Regex PhonePattern = R(@"(?<![\w+])\+?\d[\d \-()]{7,16}\d(?!\w)");
    private static readonly Regex PhoneLabel = R(@"\b(phone|ph|tel|telephone|mobile|mob|cell|contact)\b", RegexOptions.IgnoreCase);

    /// <summary>Category order for ties (same place, same length): the more specific first.</summary>
    private static readonly string[] Priority =
    [
        AiMaskingCategories.SensitiveFields, AiMaskingCategories.Email, AiMaskingCategories.Iban, AiMaskingCategories.CardNumber,
        AiMaskingCategories.Aadhaar, AiMaskingCategories.Ssn, AiMaskingCategories.Pan, AiMaskingCategories.Ifsc, AiMaskingCategories.SwiftBic,
        AiMaskingCategories.AccountNumber, AiMaskingCategories.Phone,
    ];

    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        [AiMaskingCategories.CardNumber] = "CARD_NUMBER", [AiMaskingCategories.Iban] = "IBAN", [AiMaskingCategories.AccountNumber] = "ACCOUNT_NUMBER",
        [AiMaskingCategories.Ifsc] = "IFSC", [AiMaskingCategories.SwiftBic] = "SWIFT_BIC", [AiMaskingCategories.Aadhaar] = "AADHAAR",
        [AiMaskingCategories.Pan] = "PAN", [AiMaskingCategories.Ssn] = "SSN", [AiMaskingCategories.Email] = "EMAIL",
        [AiMaskingCategories.Phone] = "PHONE", [AiMaskingCategories.SensitiveFields] = "SENSITIVE",
    };

    /// <summary>Masked copies of the entries (same IDs and boxes, no word positions) and the mask to restore answers with.</summary>
    public static (IReadOnlyList<AiTextEntry> Entries, AiMask Mask) Apply(IReadOnlyList<AiTextEntry> entries, AiMaskingPolicy policy, IEnumerable<string>? sensitiveValues = null)
    {
        var mask = new AiMask();
        if (!policy.IsOn) return (entries, mask);
        var values = SensitiveValues(policy, sensitiveValues);
        var masked = entries.Select(e => e with { Text = MaskText(e.Text, policy, values, mask), Words = [] }).ToList();
        return (masked, mask);
    }

    /// <summary>The text with every sensitive value replaced by its placeholder.</summary>
    public static string MaskText(string text, AiMaskingPolicy policy, IReadOnlyList<string> sensitiveValues, AiMask mask)
    {
        var found = Find(text, policy, sensitiveValues);
        if (found.Count == 0) return text;
        // Placeholders are numbered in reading order; the text is then rebuilt around them.
        var result = new System.Text.StringBuilder(text.Length);
        var at = 0;
        foreach (var f in found.OrderBy(f => f.Start))
        {
            var value = text.Substring(f.Start, f.Length);
            result.Append(text, at, f.Start - at).Append(mask.PlaceholderFor(Labels[f.Category], value, Shape(f.Category, value, policy.KeepLastFour)));
            at = f.Start + f.Length;
        }

        return result.Append(text, at, text.Length - at).ToString();
    }

    /// <summary>Every sensitive value in <paramref name="text"/> the policy covers, without overlaps.</summary>
    public static IReadOnlyList<Found> Find(string text, AiMaskingPolicy policy, IReadOnlyList<string>? sensitiveValues = null)
    {
        var all = new List<Found>();
        if (string.IsNullOrEmpty(text) || !policy.IsOn) return all;

        void Add(string category, Regex pattern, Func<string, bool>? valid = null)
        {
            if (!policy.Covers(category)) return;
            foreach (Match m in pattern.Matches(text))
                if (valid is null || valid(m.Value)) all.Add(new Found(m.Index, m.Length, category));
        }

        if (policy.Covers(AiMaskingCategories.SensitiveFields))
        {
            foreach (var value in sensitiveValues ?? [])
            {
                for (var at = text.IndexOf(value, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.OrdinalIgnoreCase))
                    all.Add(new Found(at, value.Length, AiMaskingCategories.SensitiveFields));
            }
        }

        Add(AiMaskingCategories.Email, EmailPattern);
        Add(AiMaskingCategories.Iban, IbanPattern, v => IbanValid(Compact(v)));
        Add(AiMaskingCategories.CardNumber, CardPattern, v => Digits(v) is { Length: >= 13 and <= 19 } d && Luhn(d));
        Add(AiMaskingCategories.Aadhaar, AadhaarPattern, v => Verhoeff(Digits(v)));
        Add(AiMaskingCategories.Ssn, SsnPattern);
        Add(AiMaskingCategories.Pan, PanPattern);
        Add(AiMaskingCategories.Ifsc, IfscPattern);
        if (SwiftLabel.IsMatch(text)) Add(AiMaskingCategories.SwiftBic, SwiftPattern, v => !string.Equals(v, "SWIFT", StringComparison.Ordinal));
        if (AccountLabel.IsMatch(text)) Add(AiMaskingCategories.AccountNumber, AccountPattern);
        var phoneLabel = PhoneLabel.IsMatch(text);
        Add(AiMaskingCategories.Phone, PhonePattern, v =>
        {
            var d = Digits(v);
            return d.Length is >= 10 and <= 15 && (v.StartsWith('+') || phoneLabel || (d.Length == 10 && d[0] is >= '6' and <= '9'));
        });

        var chosen = new List<Found>();
        foreach (var f in all.OrderBy(f => f.Start).ThenByDescending(f => f.Length).ThenBy(f => Array.IndexOf(Priority, f.Category)))
        {
            if (chosen.Count > 0 && f.Start < chosen[^1].Start + chosen[^1].Length) continue;
            chosen.Add(f);
        }

        return chosen;
    }

    private static IReadOnlyList<string> SensitiveValues(AiMaskingPolicy policy, IEnumerable<string>? values) =>
        !policy.Covers(AiMaskingCategories.SensitiveFields)
            ? []
            : (values ?? []).Select(v => v?.Trim() ?? string.Empty).Where(v => v.Length >= 3)
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(v => v.Length).ToList();

    /// <summary>What the placeholder says about the value: its kind of shape, never the value (last four digits only when allowed).</summary>
    public static string Shape(string category, string value, bool keepLastFour)
    {
        var digits = Digits(value);
        var shape = category switch
        {
            AiMaskingCategories.Email => "email address",
            AiMaskingCategories.CardNumber or AiMaskingCategories.AccountNumber or AiMaskingCategories.Aadhaar or AiMaskingCategories.Ssn
                or AiMaskingCategories.Phone => $"{digits.Length} digits",
            _ => $"{value.Count(char.IsLetterOrDigit)} characters",
        };
        var numeric = category is AiMaskingCategories.CardNumber or AiMaskingCategories.AccountNumber or AiMaskingCategories.Aadhaar
            or AiMaskingCategories.Ssn or AiMaskingCategories.Iban or AiMaskingCategories.Phone;
        return keepLastFour && numeric && digits.Length >= 6 ? $"{shape}, ends {digits[^4..]}" : shape;
    }

    private static string Digits(string value) => new(value.Where(char.IsDigit).ToArray());

    private static string Compact(string value) => new(value.Where(c => !char.IsWhiteSpace(c)).ToArray());

    /// <summary>Card number check digit.</summary>
    public static bool Luhn(string digits)
    {
        var sum = 0;
        var doubleIt = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var d = digits[i] - '0';
            if (doubleIt && (d *= 2) > 9) d -= 9;
            sum += d;
            doubleIt = !doubleIt;
        }

        return digits.Length > 0 && sum % 10 == 0;
    }

    /// <summary>IBAN check (ISO 13616): the rearranged number, letters as 10-35, is 1 modulo 97.</summary>
    public static bool IbanValid(string iban)
    {
        if (iban.Length is < 15 or > 34) return false;
        var rearranged = iban[4..] + iban[..4];
        var remainder = 0;
        foreach (var c in rearranged)
        {
            int value;
            if (char.IsDigit(c)) value = c - '0';
            else if (c is >= 'A' and <= 'Z') value = c - 'A' + 10;
            else return false;
            remainder = value >= 10 ? (remainder * 100 + value) % 97 : (remainder * 10 + value) % 97;
        }

        return remainder == 1;
    }

    private static readonly int[,] VerhoeffD =
    {
        { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }, { 1, 2, 3, 4, 0, 6, 7, 8, 9, 5 }, { 2, 3, 4, 0, 1, 7, 8, 9, 5, 6 }, { 3, 4, 0, 1, 2, 8, 9, 5, 6, 7 },
        { 4, 0, 1, 2, 3, 9, 5, 6, 7, 8 }, { 5, 9, 8, 7, 6, 0, 4, 3, 2, 1 }, { 6, 5, 9, 8, 7, 1, 0, 4, 3, 2 }, { 7, 6, 5, 9, 8, 2, 1, 0, 4, 3 },
        { 8, 7, 6, 5, 9, 3, 2, 1, 0, 4 }, { 9, 8, 7, 6, 5, 4, 3, 2, 1, 0 },
    };

    private static readonly int[,] VerhoeffP =
    {
        { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }, { 1, 5, 7, 6, 2, 8, 3, 0, 9, 4 }, { 5, 8, 0, 3, 7, 9, 6, 1, 4, 2 }, { 8, 9, 1, 6, 0, 4, 3, 5, 2, 7 },
        { 9, 4, 5, 3, 1, 2, 6, 8, 7, 0 }, { 4, 2, 8, 6, 5, 7, 3, 9, 0, 1 }, { 2, 7, 9, 3, 8, 0, 6, 4, 1, 5 }, { 7, 0, 4, 6, 9, 1, 3, 2, 5, 8 },
    };

    /// <summary>Aadhaar check digit (Verhoeff), over all 12 digits.</summary>
    public static bool Verhoeff(string digits)
    {
        if (digits.Length != 12) return false;
        var c = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            c = VerhoeffD[c, VerhoeffP[i % 8, digits[digits.Length - 1 - i] - '0']];
        }

        return c == 0;
    }
}
