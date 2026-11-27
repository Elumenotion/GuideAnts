namespace GuideAntsApi.DatabaseCopy;

/// <param name="SqlServerSelect">What the SQL Server SELECT reads: <c>[Name]</c>, or a CAST to text for a vector column.</param>
/// <param name="IsDeferred">Written as NULL by the COPY and set by an UPDATE once every table is loaded (breaks a foreign-key cycle).</param>
public sealed record CopyColumn(
    string SqlServerName,
    string SqlServerSelect,
    string PostgresName,
    string PostgresStoreType,
    bool IsKey,
    bool IsDeferred,
    ColumnConversion Conversion);

public sealed record CopyTable(
    string SqlServerSchema,
    string SqlServerName,
    string PostgresSchema,
    string PostgresName,
    IReadOnlyList<CopyColumn> Columns)
{
    public IReadOnlyList<CopyColumn> KeyColumns => Columns.Where(c => c.IsKey).ToList();

    public IReadOnlyList<CopyColumn> DeferredColumns => Columns.Where(c => c.IsDeferred).ToList();
}

/// <param name="Tables">In foreign-key order: principals before dependents.</param>
public sealed record CopyPlan(IReadOnlyList<CopyTable> Tables);

public sealed class UnsupportedColumnException(string table, string column, string storeType)
    : Exception($"{table}.{column} has store type {storeType}, which the copy doesn't support.");
