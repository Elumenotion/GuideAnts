namespace GuideAntsApi.DatabaseCopy;

/// <summary>The only three ways the copy changes a value on purpose.</summary>
public enum ChangeKind
{
    DateCutToMicroseconds,
    NulReplaced,
    LoneSurrogateReplaced,
}

public sealed record ChangeCount(string Table, string Column, ChangeKind Kind, long Values);

public sealed class ChangeCounts
{
    private readonly Dictionary<(string Table, string Column, ChangeKind Kind), long> _counts = new();

    public void Add(string table, string column, ChangeKind kind)
    {
        var key = (table, column, kind);
        _counts[key] = _counts.GetValueOrDefault(key) + 1;
    }

    /// <summary>Ordered by table, then column, then kind, comparing names ordinally.</summary>
    public IReadOnlyList<ChangeCount> Entries => _counts
        .OrderBy(e => e.Key.Table, StringComparer.Ordinal)
        .ThenBy(e => e.Key.Column, StringComparer.Ordinal)
        .ThenBy(e => e.Key.Kind)
        .Select(e => new ChangeCount(e.Key.Table, e.Key.Column, e.Key.Kind, e.Value))
        .ToList();
}
