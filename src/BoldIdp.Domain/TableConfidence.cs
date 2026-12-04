namespace BoldIdp.Domain;

/// <summary>
/// Confidence of a table read as one unit. A row is scored 0.6 x its weakest cell + 0.4 x the average of its cells, so one bad cell pulls the row down
/// without hiding the rest. The table takes the score of its weakest row. Scores may arrive as 0-1 or 0-100; results are 0-1 with two decimals.
/// </summary>
public static class TableConfidence
{
    public static decimal Row(IReadOnlyCollection<decimal> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (cells.Count == 0) return 0m;
        var scores = cells.Select(ConfidenceCalculator.Normalize).ToList();
        return Math.Round(0.6m * scores.Min() + 0.4m * scores.Average(), 2, MidpointRounding.AwayFromZero);
    }

    public static decimal Table(IEnumerable<IReadOnlyCollection<decimal>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var scored = rows.Where(r => r.Count > 0).Select(Row).ToList();
        return scored.Count == 0 ? 0m : scored.Min();
    }
}
