using BoldIdp.Domain.Reviews;

namespace BoldIdp.Application.Reviews.Audit;

/// <summary>One recorded change of a field during replay. <see cref="IsRevert"/> is true when the new value equals a value the field held earlier.</summary>
public sealed record ReplayStep(DateTime OccurredAt, string? Before, string? After, string? StatusAfter, bool IsRevert);

public sealed record ReplayFieldState(Guid FieldId, string FieldName, string? Value, string? Status, IReadOnlyList<ReplayStep> History);

/// <summary>Reconstructed field state plus every continuity violation found (empty = the audit trail is internally consistent).</summary>
public sealed record ReviewAuditReplayResult(IReadOnlyDictionary<Guid, ReplayFieldState> Fields, IReadOnlyList<string> Violations)
{
    public bool IsConsistent => Violations.Count == 0;
}

/// <summary>
/// Rebuilds field state progression from <c>FieldModified</c> audit entries (S-004R §8.3) and validates that the history is continuous:
/// each entry's "before" value must equal the previous "after" value (or the supplied initial value for the first change).
/// Entries are replayed chronologically (<c>OccurredAt</c>, then store <c>Sequence</c>) regardless of input order.
/// </summary>
public static class ReviewAuditReplay
{
    public static ReviewAuditReplayResult Replay(IEnumerable<ReviewAudit> entries, IReadOnlyDictionary<Guid, string?>? initialValues = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var violations = new List<string>();
        var seen = new Dictionary<Guid, List<string?>>();
        var steps = new Dictionary<Guid, List<ReplayStep>>();
        var names = new Dictionary<Guid, string>();
        var current = new Dictionary<Guid, (string? Value, string? Status)>();

        var ordered = entries
            .Where(e => string.Equals(e.EventType, nameof(FieldModified), StringComparison.Ordinal))
            .OrderBy(e => e.OccurredAt).ThenBy(e => e.Sequence)
            .ToArray();

        foreach (var e in ordered)
        {
            var fieldId = e.FieldId ?? (e.Metadata.TryGetValue("fieldId", out var raw) && Guid.TryParse(raw, out var parsed) ? parsed : (Guid?)null);
            if (fieldId is null)
            {
                violations.Add($"Entry {e.Id}: FieldModified without a field id.");
                continue;
            }

            var id = fieldId.Value;
            var before = Normalize(e.Metadata.GetValueOrDefault("beforeValue"));
            var after = Normalize(e.Metadata.GetValueOrDefault("afterValue"));
            var statusAfter = Normalize(e.Metadata.GetValueOrDefault("afterStatus"));
            names[id] = e.Metadata.GetValueOrDefault("fieldName") ?? names.GetValueOrDefault(id) ?? string.Empty;

            if (!seen.TryGetValue(id, out var values))
            {
                values = new List<string?>();
                if (initialValues is not null && initialValues.TryGetValue(id, out var initial))
                {
                    values.Add(Normalize(initial));
                }

                seen[id] = values;
                steps[id] = new List<ReplayStep>();
                if (values.Count > 0 && values[^1] != before)
                {
                    violations.Add($"Field {id}: first change expects '{values[^1]}' as before-value but found '{before}'.");
                }
            }
            else if (values[^1] != before)
            {
                violations.Add($"Field {id}: change at {e.OccurredAt:O} expects '{values[^1]}' as before-value but found '{before}'.");
            }

            var isRevert = values.Contains(after);
            if (values.Count == 0)
            {
                values.Add(before);
            }

            values.Add(after);
            steps[id].Add(new ReplayStep(e.OccurredAt, before, after, statusAfter, isRevert));
            current[id] = (after, statusAfter);
        }

        var fields = current.ToDictionary(
            kv => kv.Key,
            kv => new ReplayFieldState(kv.Key, names[kv.Key], kv.Value.Value, kv.Value.Status, steps[kv.Key]));
        return new ReviewAuditReplayResult(fields, violations);
    }

    private static string? Normalize(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
