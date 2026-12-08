namespace GuideAntsApi.DatabaseCopy;

public sealed record ForeignKeyEdge(string Name, string DependentTable, string PrincipalTable, bool IsNullable);

public sealed record TableOrder(IReadOnlyList<string> Tables, IReadOnlySet<string> DeferredForeignKeys);

public sealed class ForeignKeyCycleException(IReadOnlyList<string> tables)
    : Exception($"These tables form a foreign-key cycle with no nullable column to break it: {string.Join(", ", tables)}")
{
    public IReadOnlyList<string> Tables { get; } = tables;
}

public static class ForeignKeyOrder
{
    /// <summary>
    /// Orders tables so principals come before dependents. When tables block each other, the cycle is broken by
    /// deferring nullable foreign keys: the copy writes those columns as NULL and fills them in afterwards.
    /// </summary>
    public static TableOrder Compute(IReadOnlyCollection<string> tables, IReadOnlyCollection<ForeignKeyEdge> edges)
    {
        var unplaced = new SortedSet<string>(tables, StringComparer.Ordinal);
        var live = edges.Where(e => e.DependentTable != e.PrincipalTable).ToList();
        var deferred = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<string>();

        List<ForeignKeyEdge> Blocking(string table)
            => live.Where(e => e.DependentTable == table && unplaced.Contains(e.PrincipalTable) && !deferred.Contains(e.Name)).ToList();

        while (unplaced.Count > 0)
        {
            var next = unplaced.FirstOrDefault(t => Blocking(t).Count == 0);
            if (next is null)
            {
                var breakable = unplaced
                    .Select(t => (Table: t, Blockers: Blocking(t)))
                    .Where(x => x.Blockers.All(b => b.IsNullable))
                    .OrderBy(x => x.Blockers.Count)
                    .ThenBy(x => x.Table, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (breakable.Table is null)
                {
                    throw new ForeignKeyCycleException(unplaced.ToList());
                }

                foreach (var blocker in breakable.Blockers)
                {
                    deferred.Add(blocker.Name);
                }

                next = breakable.Table;
            }

            ordered.Add(next);
            unplaced.Remove(next);
        }

        return new TableOrder(ordered, deferred);
    }
}
