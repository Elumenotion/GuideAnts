using Npgsql;

namespace GuideAntsApi.DatabaseCopy;

/// <summary>
/// Values of the columns that break a foreign-key cycle. The copy writes them as NULL; once every table is loaded they're
/// set here, in the same transaction. Only the row's key and its non-null deferred values are kept in memory.
/// </summary>
public sealed class DeferredValues
{
    private const int BatchSize = 1000;
    private readonly List<(CopyTable Table, object?[] Key, object?[] Values)> _pending = [];

    public void Add(CopyTable table, object?[] keyValues, object?[] deferredValues)
        => _pending.Add((table, keyValues, deferredValues));

    public async Task ApplyAsync(NpgsqlConnection target, CancellationToken ct)
    {
        foreach (var chunk in _pending.Chunk(BatchSize))
        {
            await using var batch = new NpgsqlBatch(target);
            foreach (var (table, key, values) in chunk)
            {
                var deferredColumns = table.DeferredColumns;
                var keyColumns = table.KeyColumns;
                var sets = deferredColumns.Select((c, i) => $"\"{c.PostgresName}\" = ${i + 1}");
                var wheres = keyColumns.Select((c, i) => $"\"{c.PostgresName}\" = ${deferredColumns.Count + i + 1}");
                var command = new NpgsqlBatchCommand(
                    $"UPDATE \"{table.PostgresSchema}\".\"{table.PostgresName}\" SET {string.Join(", ", sets)} WHERE {string.Join(" AND ", wheres)}");
                foreach (var value in values.Concat(key))
                {
                    command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
                }

                batch.BatchCommands.Add(command);
            }

            await batch.ExecuteNonQueryAsync(ct);
        }

        _pending.Clear();
    }
}
