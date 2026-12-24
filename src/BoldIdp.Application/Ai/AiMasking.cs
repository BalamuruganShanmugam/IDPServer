using System.Text;
using System.Text.RegularExpressions;
using BoldIdp.Domain.Ai;

namespace BoldIdp.Application.Ai;

/// <summary>Masking On or Off (requirements FR-7). On masks personal data found in the text (email, phone, SSN and so on); Off masks nothing.</summary>
public sealed record AiMaskingPolicy(bool IsOn)
{
    public static AiMaskingPolicy Off { get; } = new(false);

    public static AiMaskingPolicy On { get; } = new(true);

    /// <summary>Any saved mode other than Off counts as On, including values saved before masking became On/Off.</summary>
    public static AiMaskingPolicy From(TenantAiSettings? settings) =>
        settings is null || settings.MaskingMode == AiMaskingMode.Off ? Off : On;
}

/// <summary>A sensitive value found in the text, and what kind it is (its name becomes the placeholder's label, such as EMAIL_ADDRESS).</summary>
public sealed record AiSensitiveValue(string FieldName, string Value);

/// <summary>Finds personal data (email, phone, SSN, card numbers and so on) in a text. Implemented over the Syncfusion AI SDK in Infrastructure.</summary>
public interface IAiSensitiveDetector
{
    IReadOnlyList<AiSensitiveValue> Detect(string text);
}

/// <summary>
/// The placeholders of one request and the real values behind them. Values never leave the server: the LLM sees
/// <c>[ACCOUNT_NUMBER#1: 12 digits]</c>, and any placeholder in its answer is put back to the real value here, before grounding.
/// The same value always gets the same placeholder.
/// </summary>
public sealed class AiMask
{
    private static readonly Regex Placeholder = new(@"\[([A-Z0-9_]+)#(\d+)(?::[^\]\r\n]*)?\]", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private readonly Dictionary<string, string> _originals = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Label, string Value), string> _keys = new();
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

    /// <summary>How many different values were masked.</summary>
    public int Count => _originals.Count;

    internal string PlaceholderFor(string label, string value)
    {
        if (!_keys.TryGetValue((label, value), out var key))
        {
            var n = _counts.TryGetValue(label, out var c) ? c + 1 : 1;
            _counts[label] = n;
            key = $"{label}#{n}";
            _keys[(label, value)] = key;
            _originals[key] = value;
        }

        return $"[{key}: {AiMasking.Shape(value)}]";
    }

    /// <summary>Puts the real values back in place of every known placeholder (with or without its shape text).</summary>
    public string? Unmask(string? text) =>
        text is null || _originals.Count == 0
            ? text
            : Placeholder.Replace(text, m => _originals.TryGetValue($"{m.Groups[1].Value}#{m.Groups[2].Value}", out var original) ? original : m.Value);
}

/// <summary>
/// Masks the sensitive values found in the text wherever they appear in the text sent to AI (requirements FR-7). Pure.
/// </summary>
public static class AiMasking
{
    /// <summary>Values shorter than this are left alone, so a "1" or "No" is not masked all over the document.</summary>
    public const int MinLength = 3;

    public sealed record Found(int Start, int Length, string Label);

    /// <summary>Masks the personal data the detector finds anywhere in the text, so the same value is masked wherever it appears.</summary>
    public static (IReadOnlyList<AiTextEntry> Entries, AiMask Mask) Apply(IReadOnlyList<AiTextEntry> entries, AiMaskingPolicy policy, IAiSensitiveDetector? detector) =>
        Apply(entries, policy, policy.IsOn && detector is not null ? entries.SelectMany(e => detector.Detect(e.Text)).ToList() : null);

    /// <summary>Masked copies of the entries (same IDs and boxes, no word positions) and the mask to restore answers with.</summary>
    public static (IReadOnlyList<AiTextEntry> Entries, AiMask Mask) Apply(
        IReadOnlyList<AiTextEntry> entries, AiMaskingPolicy policy, IEnumerable<AiSensitiveValue>? sensitiveValues = null)
    {
        var mask = new AiMask();
        var values = Usable(sensitiveValues);
        if (!policy.IsOn || values.Count == 0) return (entries, mask);
        var masked = entries.Select(e => e with { Text = MaskText(e.Text, values, mask), Words = [] }).ToList();
        return (masked, mask);
    }

    /// <summary>The text with every sensitive value replaced by its placeholder, numbered in reading order.</summary>
    public static string MaskText(string text, IReadOnlyList<AiSensitiveValue> values, AiMask mask)
    {
        var found = Find(text, values);
        if (found.Count == 0) return text;
        var result = new StringBuilder(text.Length);
        var at = 0;
        foreach (var f in found)
        {
            result.Append(text, at, f.Start - at).Append(mask.PlaceholderFor(f.Label, text.Substring(f.Start, f.Length)));
            at = f.Start + f.Length;
        }

        return result.Append(text, at, text.Length - at).ToString();
    }

    /// <summary>Every place a sensitive value appears (case ignored), in reading order; where two overlap, the longer wins.</summary>
    public static IReadOnlyList<Found> Find(string text, IReadOnlyList<AiSensitiveValue> values)
    {
        var all = new List<Found>();
        if (string.IsNullOrEmpty(text)) return all;
        foreach (var v in values)
        {
            for (var at = text.IndexOf(v.Value, StringComparison.OrdinalIgnoreCase); at >= 0;
                 at = text.IndexOf(v.Value, at + v.Value.Length, StringComparison.OrdinalIgnoreCase))
            {
                all.Add(new Found(at, v.Value.Length, Label(v.FieldName)));
            }
        }

        var chosen = new List<Found>();
        foreach (var f in all.OrderBy(f => f.Start).ThenByDescending(f => f.Length))
        {
            if (chosen.Count > 0 && f.Start < chosen[^1].Start + chosen[^1].Length) continue;
            chosen.Add(f);
        }

        return chosen;
    }

    /// <summary>The placeholder label for a field: <c>AccountNumber</c> and <c>LineItems[2].Account No</c> become <c>ACCOUNT_NUMBER</c> and <c>ACCOUNT_NO</c>.</summary>
    public static string Label(string fieldName)
    {
        var name = AiTableExtraction.WithoutRowMarks(fieldName ?? string.Empty);
        name = name[(name.LastIndexOf('.') + 1)..];
        var label = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (!char.IsAsciiLetterOrDigit(c))
            {
                if (label.Length > 0 && label[^1] != '_') label.Append('_');
                continue;
            }

            if (char.IsUpper(c) && i > 0 && char.IsLower(name[i - 1]) && label.Length > 0 && label[^1] != '_') label.Append('_');
            label.Append(char.ToUpperInvariant(c));
        }

        var text = label.ToString().Trim('_');
        return text.Length == 0 ? "SENSITIVE" : text;
    }

    /// <summary>What the LLM may know about a masked value: its length, and whether it is all digits.</summary>
    public static string Shape(string value)
    {
        var digits = value.Count(char.IsAsciiDigit);
        return digits > 0 && value.All(c => char.IsAsciiDigit(c) || c is ' ' or '-')
            ? $"{digits} digits"
            : $"{value.Length} characters";
    }

    private static List<AiSensitiveValue> Usable(IEnumerable<AiSensitiveValue>? values) =>
        (values ?? [])
            .Select(v => v with { Value = v.Value?.Trim() ?? string.Empty })
            .Where(v => v.Value.Length >= MinLength)
            .DistinctBy(v => v.Value, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(v => v.Value.Length)
            .ToList();
}
