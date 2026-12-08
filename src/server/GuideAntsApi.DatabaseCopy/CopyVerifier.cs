using System.Data;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace GuideAntsApi.DatabaseCopy;

public sealed record VerificationResult(long SourceRows, long TargetRows, long Missing, long Extra, long Different, IReadOnlyList<string> ExampleKeys)
{
    public bool Matches => Missing == 0 && Extra == 0 && Different == 0 && SourceRows == TargetRows;
}

public static class CopyVerifier
{
    private const int MaxExamples = 3;

    /// <summary>
    /// Reads every row of the table from both databases and compares fingerprints by primary key. SQL Server values go
    /// through the same conversions the copy used, so only a difference nobody asked for shows up.
    /// </summary>
    public static async Task<VerificationResult> VerifyAsync(SqlConnection source, NpgsqlConnection target, CopyTable table, CancellationToken ct)
    {
        var columns = table.Columns;
        var keyIndexes = table.KeyColumns.Select(k => columns.ToList().IndexOf(k)).ToArray();
        var expected = new Dictionary<string, UInt128>(StringComparer.Ordinal);

        long sourceRows = 0;
        await using (var select = source.CreateCommand())
        {
            select.CommandText = $"SELECT {string.Join(", ", columns.Select(c => c.SqlServerSelect))} FROM [{table.SqlServerSchema}].[{table.SqlServerName}]";
            select.CommandTimeout = 0;
            await using var reader = await select.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct);
            var values = new object?[columns.Count];
            while (await reader.ReadAsync(ct))
            {
                for (var i = 0; i < columns.Count; i++)
                {
                    values[i] = columns[i].Conversion.ToPostgres(await TableCopier.ReadSourceValueAsync(reader, i, columns[i], ct), null);
                }

                expected[RowFingerprint.Key(keyIndexes.Select(i => values[i]).ToArray())] = RowFingerprint.Compute(values);
                sourceRows++;
            }
        }

        long targetRows = 0, extra = 0, different = 0;
        var examples = new List<string>();
        void Example(string label, string key)
        {
            if (examples.Count < MaxExamples)
            {
                examples.Add($"{label} {key}");
            }
        }

        await using (var select = new NpgsqlCommand(
            $"SELECT {string.Join(", ", columns.Select(c => $"\"{c.PostgresName}\""))} FROM \"{table.PostgresSchema}\".\"{table.PostgresName}\"", target))
        {
            select.CommandTimeout = 0;
            await using var reader = await select.ExecuteReaderAsync(ct);
            var values = new object?[columns.Count];
            while (await reader.ReadAsync(ct))
            {
                targetRows++;
                for (var i = 0; i < columns.Count; i++)
                {
                    values[i] = await reader.IsDBNullAsync(i, ct) ? null : reader.GetValue(i);
                }

                var key = RowFingerprint.Key(keyIndexes.Select(i => values[i]).ToArray());
                if (!expected.Remove(key, out var fingerprint))
                {
                    extra++;
                    Example("extra", key);
                }
                else if (fingerprint != RowFingerprint.Compute(values))
                {
                    different++;
                    Example("different", key);
                }
            }
        }

        foreach (var key in expected.Keys.Take(MaxExamples))
        {
            Example("missing", key);
        }

        return new VerificationResult(sourceRows, targetRows, expected.Count, extra, different, examples);
    }
}
