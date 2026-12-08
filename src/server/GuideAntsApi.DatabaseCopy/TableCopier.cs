using System.Data;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace GuideAntsApi.DatabaseCopy;

public static class TableCopier
{
    /// <summary>Streams one SQL Server table into a binary COPY. Returns the number of rows written.</summary>
    public static async Task<long> CopyAsync(
        SqlConnection source, NpgsqlConnection target, CopyTable table, ChangeCounts changes, DeferredValues deferred, CancellationToken ct)
    {
        var columns = table.Columns;
        await using var select = source.CreateCommand();
        select.CommandText = $"SELECT {string.Join(", ", columns.Select(c => c.SqlServerSelect))} FROM [{table.SqlServerSchema}].[{table.SqlServerName}]";
        select.CommandTimeout = 0;
        await using var reader = await select.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct);

        var copyCommand = $"COPY \"{table.PostgresSchema}\".\"{table.PostgresName}\" ({string.Join(", ", columns.Select(c => $"\"{c.PostgresName}\""))}) FROM STDIN (FORMAT BINARY)";
        var keyIndexes = table.KeyColumns.Select(k => columns.ToList().IndexOf(k)).ToArray();
        var deferredIndexes = table.DeferredColumns.Select(d => columns.ToList().IndexOf(d)).ToArray();
        var typeNames = columns.Select(c => TypeName(c.PostgresStoreType)).ToArray();

        await using var importer = await target.BeginBinaryImportAsync(copyCommand, ct);
        var converted = new object?[columns.Count];
        long rows = 0;
        while (await reader.ReadAsync(ct))
        {
            for (var i = 0; i < columns.Count; i++)
            {
                var column = columns[i];
                converted[i] = column.Conversion.ToPostgres(
                    await ReadSourceValueAsync(reader, i, column, ct),
                    kind => changes.Add(table.PostgresName, column.PostgresName, kind));
            }

            if (deferredIndexes.Length > 0 && deferredIndexes.Any(i => converted[i] is not null))
            {
                deferred.Add(table, keyIndexes.Select(i => converted[i]).ToArray(), deferredIndexes.Select(i => converted[i]).ToArray());
                foreach (var i in deferredIndexes)
                {
                    converted[i] = null;
                }
            }

            await importer.StartRowAsync(ct);
            for (var i = 0; i < columns.Count; i++)
            {
                if (converted[i] is null)
                {
                    await importer.WriteNullAsync(ct);
                }
                else
                {
                    await importer.WriteAsync(converted[i], typeNames[i], ct);
                }
            }

            rows++;
        }

        await importer.CompleteAsync(ct);
        return rows;
    }

    /// <summary>
    /// The raw SQL Server value of column <paramref name="index"/>, or null. A vector is read natively as <c>float[]</c>:
    /// casting it to JSON text loses float precision.
    /// </summary>
    public static async Task<object?> ReadSourceValueAsync(SqlDataReader reader, int index, CopyColumn column, CancellationToken ct)
    {
        if (await reader.IsDBNullAsync(index, ct))
        {
            return null;
        }

        if (column.PostgresStoreType.StartsWith("vector", StringComparison.OrdinalIgnoreCase))
        {
            var vector = reader.GetSqlVector<float>(index);
            return vector.IsNull ? null : vector.Memory.ToArray();
        }

        return reader.GetValue(index);
    }

    /// <summary>The Postgres data type name Npgsql's binary importer takes for a column's store type.</summary>
    internal static string TypeName(string storeType) => storeType.Split('(')[0].Trim().ToLowerInvariant() switch
    {
        "character varying" => "varchar",
        "timestamp with time zone" => "timestamptz",
        "double precision" => "float8",
        "real" => "float4",
        "smallint" => "int2",
        "integer" => "int4",
        "bigint" => "int8",
        "boolean" => "bool",
        var other => other,
    };
}
