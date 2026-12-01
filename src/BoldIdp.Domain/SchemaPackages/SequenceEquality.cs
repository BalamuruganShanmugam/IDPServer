namespace BoldIdp.Domain.SchemaPackages;

/// <summary>Order-sensitive, element-by-element list comparison used by contracts that hold lists (M1-R1). A null list is not equal to an empty one.</summary>
internal static class SequenceEquality
{
    public static bool Equal<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Count != b.Count) return false;
        var comparer = EqualityComparer<T>.Default;
        for (var i = 0; i < a.Count; i++)
            if (!comparer.Equals(a[i], b[i])) return false;
        return true;
    }

    public static int Hash<T>(IReadOnlyList<T>? list)
    {
        if (list is null) return -1;
        var hash = new HashCode();
        hash.Add(list.Count);
        foreach (var item in list) hash.Add(item);
        return hash.ToHashCode();
    }
}
