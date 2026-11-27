using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using GuideAntsApi.DatabaseCopy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace GuideAntsApi.DatabaseParity.Tests.DatabaseCopy;

/// <summary>
/// Writes two rows into every table of a migrated SQL Server database, generated from the model so a new table is
/// covered automatically: a "values" row with every property set (booleans and enums opposite to their defaults,
/// edge values for dates, text and vectors) and a "nulls" row with every nullable property NULL.
/// </summary>
public static class CopySourceSeeder
{
    public const int ExtraDocumentChunks = 2000;
    private const int VectorDimensions = 1536;

    private enum Kind { Values, Nulls }

    private static readonly DateTime ValuesDate = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Unspecified).AddTicks(1234560);
    private static readonly DateTime NullsDate = new DateTime(2026, 3, 5, 6, 7, 8, DateTimeKind.Unspecified).AddTicks(6543210);
    private static readonly DateTime SubMicrosecondDate = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc).AddTicks(1234567);

    /// <summary>Values that satisfy check constraints, and the edge values, by "Table.Column". Null Func result means "no override".</summary>
    private static readonly Dictionary<string, Func<Kind, object?>> Overrides = new(StringComparer.Ordinal)
    {
        ["ConversationTurns.Status"] = _ => "completed",
        ["ConversationTurnTraces.CaptureState"] = _ => "completed",
        ["FileLineageEvents.FileKind"] = _ => 0,
        ["ConversationLocks.LockedAt"] = _ => new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
        ["ConversationLocks.ExpiresAt"] = k => k == Kind.Values ? DateTime.MaxValue : NullsDate,
        ["PublishedGuides.ShowSpeechToText"] = k => k == Kind.Values ? false : null,
        ["NotebookConversations.Title"] = k => k == Kind.Values ? "Trip \uD83D notes \uDC00 end \U0001F9F3" : null,
        ["NotebookConversationMessages.Content"] = k => k == Kind.Values ? "before\0after" : null,
        ["Projects.Created"] = k => k == Kind.Values ? SubMicrosecondDate : null,
    };

    public static async Task<CopySeed> SeedAsync(string sqlServerConnectionString, IModel sqlServerModel, CopyPlan plan)
    {
        var rows = new Dictionary<(string Table, Kind Kind), Dictionary<string, object?>>();
        var deferred = new List<(CopyTable Table, Kind Kind, string Property, object? Value)>();
        var entities = new Dictionary<string, IEntityType>(StringComparer.Ordinal);
        var counter = 0;

        foreach (var table in plan.Tables)
        {
            entities[table.SqlServerName] = sqlServerModel.GetEntityTypes()
                .Single(e => e.GetTableName() == table.SqlServerName && e.GetViewName() is null);
        }

        // Pass 1: generate both rows of every table. Deferred columns stay NULL until every principal row exists.
        foreach (var table in plan.Tables)
        {
            foreach (var kind in new[] { Kind.Values, Kind.Nulls })
            {
                rows[(table.SqlServerName, kind)] = GenerateRow(table, entities[table.SqlServerName], kind, rows, ref counter, resolveDeferred: false);
            }
        }

        // Pass 2: values-row deferred columns now point at their principal's values row.
        foreach (var table in plan.Tables.Where(t => t.DeferredColumns.Count > 0))
        {
            var entity = entities[table.SqlServerName];
            foreach (var column in table.DeferredColumns)
            {
                var property = PropertyOf(entity, table, column);
                var value = ForeignKeyValue(entity, property, Kind.Values, rows);
                rows[(table.SqlServerName, Kind.Values)][property.Name] = value;
                deferred.Add((table, Kind.Values, property.Name, value));
            }
        }

        await using var connection = new SqlConnection(sqlServerConnectionString);
        await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();

        foreach (var table in plan.Tables)
        {
            foreach (var kind in new[] { Kind.Values, Kind.Nulls })
            {
                var row = rows[(table.SqlServerName, kind)];
                var withoutDeferred = new Dictionary<string, object?>(row);
                foreach (var column in table.DeferredColumns)
                {
                    withoutDeferred[PropertyOf(entities[table.SqlServerName], table, column).Name] = null;
                }

                await InsertAsync(connection, transaction, table, entities[table.SqlServerName], withoutDeferred);
            }
        }

        foreach (var (table, _, propertyName, value) in deferred)
        {
            var entity = entities[table.SqlServerName];
            var property = entity.FindProperty(propertyName)!;
            var column = table.Columns.Single(c => c.SqlServerName == property.GetColumnName(StoreObjectIdentifier.Table(table.SqlServerName, entity.GetSchema())));
            await using var update = connection.CreateCommand();
            update.Transaction = transaction;
            var where = new StringBuilder();
            update.Parameters.Add(Param("@v", ToProvider(property, value)));
            var i = 0;
            foreach (var key in table.KeyColumns)
            {
                var keyProperty = PropertyOf(entity, table, key);
                update.Parameters.Add(Param($"@k{i}", ToProvider(keyProperty, rows[(table.SqlServerName, Kind.Values)][keyProperty.Name])));
                where.Append(i == 0 ? "" : " AND ").Append($"[{key.SqlServerName}] = @k{i}");
                i++;
            }

            update.CommandText = $"UPDATE [{table.SqlServerSchema}].[{table.SqlServerName}] SET [{column.SqlServerName}] = @v WHERE {where}";
            (await update.ExecuteNonQueryAsync()).Should1();
        }

        // Volume: many more chunks than one batch, so streaming and the embedding path are exercised for real.
        var chunkTable = plan.Tables.Single(t => t.SqlServerName == "DocumentChunks");
        var chunkEntity = entities["DocumentChunks"];
        for (var i = 0; i < ExtraDocumentChunks; i++)
        {
            var row = GenerateRow(chunkTable, chunkEntity, Kind.Values, rows, ref counter, resolveDeferred: true);
            row["ChunkIndex"] = 100 + i; // unique with ContentFileId
            await InsertAsync(connection, transaction, chunkTable, chunkEntity, row);
        }

        await transaction.CommitAsync();

        return new CopySeed(
            plan.Tables.ToDictionary(t => t.SqlServerName, t => KeyOf(t, entities[t.SqlServerName], rows[(t.SqlServerName, Kind.Values)]), StringComparer.Ordinal),
            plan.Tables.ToDictionary(t => t.SqlServerName, t => KeyOf(t, entities[t.SqlServerName], rows[(t.SqlServerName, Kind.Nulls)]), StringComparer.Ordinal));
    }

    private static void Should1(this int affected)
    {
        if (affected != 1)
        {
            throw new InvalidOperationException($"Expected the seeding UPDATE to change exactly one row, but it changed {affected}.");
        }
    }

    private static object[] KeyOf(CopyTable table, IEntityType entity, Dictionary<string, object?> row)
        => table.KeyColumns.Select(c => row[PropertyOf(entity, table, c).Name]!).ToArray();

    private static IProperty PropertyOf(IEntityType entity, CopyTable table, CopyColumn column)
    {
        var store = StoreObjectIdentifier.Table(table.SqlServerName, entity.GetSchema());
        return entity.GetProperties().Single(p => p.GetColumnName(store) == column.SqlServerName);
    }

    private static Dictionary<string, object?> GenerateRow(
        CopyTable table,
        IEntityType entity,
        Kind kind,
        Dictionary<(string Table, Kind Kind), Dictionary<string, object?>> rows,
        ref int counter,
        bool resolveDeferred)
    {
        var row = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var column in table.Columns)
        {
            var property = PropertyOf(entity, table, column);
            if (column.IsDeferred && !resolveDeferred)
            {
                row[property.Name] = null;
                continue;
            }

            counter++;
            row[property.Name] = ValueFor(table, entity, column, property, kind, rows, counter);
        }

        return row;
    }

    private static object? ValueFor(
        CopyTable table, IEntityType entity, CopyColumn column, IProperty property, Kind kind,
        Dictionary<(string Table, Kind Kind), Dictionary<string, object?>> rows, int unique)
    {
        if (Overrides.TryGetValue($"{table.SqlServerName}.{column.SqlServerName}", out var overrider) && overrider(kind) is { } overridden)
        {
            return ToClr(property, overridden);
        }

        if (property.GetContainingForeignKeys().Any())
        {
            return ForeignKeyValue(entity, property, kind, rows);
        }

        if (kind == Kind.Nulls && property.IsNullable)
        {
            return null;
        }

        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        var values = kind == Kind.Values;
        if (type == typeof(Guid)) return Guid.NewGuid();
        if (type == typeof(string))
        {
            var text = $"{column.SqlServerName}-{Guid.NewGuid():N}";
            var max = property.GetMaxLength();
            return max is not null && text.Length > max ? Guid.NewGuid().ToString("N")[..Math.Min(max.Value, 32)] : text;
        }
        if (type == typeof(bool))
        {
            var d = property.GetDefaultValue() is bool b ? b : (bool?)null;
            return values ? !(d ?? false) : d ?? false;
        }
        if (type.IsEnum)
        {
            var all = Enum.GetValues(type).Cast<object>().ToList();
            var defaultValue = property.GetDefaultValue();
            var defaultNumber = Convert.ToInt64(defaultValue is null ? Enum.ToObject(type, 0) : ToEnumNumber(defaultValue), CultureInfo.InvariantCulture);
            return values
                ? all.FirstOrDefault(v => Convert.ToInt64(v, CultureInfo.InvariantCulture) != defaultNumber) ?? all[0]
                : all.FirstOrDefault(v => Convert.ToInt64(v, CultureInfo.InvariantCulture) == defaultNumber) ?? all[0];
        }
        if (type == typeof(int)) return values ? 7 : 8;
        if (type == typeof(long)) return values ? 7L : 8L;
        if (type == typeof(short)) return values ? (short)7 : (short)8;
        if (type == typeof(byte)) return values ? (byte)7 : (byte)8;
        if (type == typeof(decimal))
        {
            // Fit the column: 12.34 doesn't fit decimal(5,4), so use the largest "nice" value the precision allows.
            var integerDigits = (property.GetPrecision() ?? 18) - (property.GetScale() ?? 2);
            return integerDigits >= 2 ? (values ? 12.34m : 12.35m) : (values ? 1.2345m : 1.2346m);
        }
        if (type == typeof(double)) return values ? 1.25 : 2.5;
        if (type == typeof(float)) return values ? 0.5f : 0.25f;
        if (type == typeof(DateTime)) return values ? ValuesDate : NullsDate;
        if (type == typeof(byte[])) return new byte[] { 1, 2, 3, 0, 255 };
        if (type == typeof(float[])) return Embedding();
        throw new NotSupportedException($"The seeder doesn't know how to generate {table.SqlServerName}.{column.SqlServerName} ({type}).");
    }

    private static object ToEnumNumber(object value) => value.GetType().IsEnum ? Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture) : value;

    private static float[] Embedding()
        => Enumerable.Range(0, VectorDimensions).Select(i => (i % 3 == 0 ? 1f / 3f : -0.5f) * (i + 1) * 1e-3f).ToArray();

    private static object? ToClr(IProperty property, object value)
    {
        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        if (value.GetType() == type) return value;
        return type.IsEnum ? Enum.ToObject(type, value) : Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
    }

    private static object? ForeignKeyValue(IEntityType entity, IProperty property, Kind kind, Dictionary<(string Table, Kind Kind), Dictionary<string, object?>> rows)
    {
        if (kind == Kind.Nulls && property.IsNullable)
        {
            return null;
        }

        var foreignKey = property.GetContainingForeignKeys().First();
        var principalTable = foreignKey.PrincipalEntityType.GetTableName()!;
        if (principalTable == entity.GetTableName())
        {
            return property.IsNullable ? null : throw new InvalidOperationException($"{principalTable}: a required self-reference can't be seeded.");
        }

        if (!rows.TryGetValue((principalTable, kind), out var principalRow))
        {
            return property.IsNullable ? null : throw new InvalidOperationException($"{entity.GetTableName()}.{property.Name}: principal {principalTable} has no {kind} row yet.");
        }

        var index = foreignKey.Properties.ToList().IndexOf(property);
        return principalRow[foreignKey.PrincipalKey.Properties[index].Name];
    }

    private static async Task InsertAsync(SqlConnection connection, SqlTransaction transaction, CopyTable table, IEntityType entity, Dictionary<string, object?> row)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var names = new List<string>();
        var placeholders = new List<string>();
        var i = 0;
        foreach (var column in table.Columns)
        {
            var property = PropertyOf(entity, table, column);
            var value = row[property.Name];
            names.Add($"[{column.SqlServerName}]");
            var parameter = $"@p{i++}";
            if (column.PostgresStoreType.StartsWith("vector", StringComparison.OrdinalIgnoreCase))
            {
                command.Parameters.Add(Param(parameter, JsonSerializer.Serialize((float[])value!)));
                placeholders.Add($"CAST({parameter} AS vector({VectorDimensions}))");
            }
            else if (ToProvider(property, value) is string text && TextRepair.HasLoneSurrogate(text))
            {
                // .NET's UTF-16 encoder replaces a lone surrogate with U+FFFD, so SqlClient can never send one as text.
                // Casting the raw UTF-16 bytes stores it exactly, as another writer (or an older app) could have.
                command.Parameters.Add(new SqlParameter(parameter, SqlDbType.VarBinary, -1) { Value = RawUtf16(text) });
                placeholders.Add($"CAST({parameter} AS nvarchar(max))");
            }
            else
            {
                command.Parameters.Add(Param(parameter, ToProvider(property, value), ProviderType(property)));
                placeholders.Add(parameter);
            }
        }

        command.CommandText = $"INSERT INTO [{table.SqlServerSchema}].[{table.SqlServerName}] ({string.Join(", ", names)}) VALUES ({string.Join(", ", placeholders)})";
        try
        {
            await command.ExecuteNonQueryAsync();
        }
        catch (SqlException e)
        {
            throw new InvalidOperationException($"Seeding {table.SqlServerName} failed: {e.Message}", e);
        }
    }

    private static byte[] RawUtf16(string text)
    {
        var bytes = new byte[text.Length * 2];
        for (var i = 0; i < text.Length; i++)
        {
            bytes[2 * i] = (byte)(text[i] & 0xFF);
            bytes[2 * i + 1] = (byte)(text[i] >> 8);
        }

        return bytes;
    }

    private static object? ToProvider(IProperty property, object? value)
    {
        if (value is null)
        {
            return null;
        }

        var converter = property.GetValueConverter() ?? property.GetTypeMapping().Converter;
        return converter?.ConvertToProvider(value) ?? value;
    }

    /// <summary>The provider-side CLR type, so a NULL is sent typed (an untyped NULL is nvarchar, which a varbinary column rejects).</summary>
    private static Type ProviderType(IProperty property)
    {
        var converter = property.GetValueConverter() ?? property.GetTypeMapping().Converter;
        var type = converter?.ProviderClrType ?? property.ClrType;
        return Nullable.GetUnderlyingType(type) ?? type;
    }

    private static SqlParameter Param(string name, object? value, Type? providerType = null) => value switch
    {
        null when providerType == typeof(byte[]) => new SqlParameter(name, SqlDbType.VarBinary, -1) { Value = DBNull.Value },
        null when providerType == typeof(Guid) => new SqlParameter(name, SqlDbType.UniqueIdentifier) { Value = DBNull.Value },
        null when providerType == typeof(DateTime) => new SqlParameter(name, SqlDbType.DateTime2) { Value = DBNull.Value },
        null => new SqlParameter(name, DBNull.Value),
        DateTime d => new SqlParameter(name, SqlDbType.DateTime2) { Value = d },
        string s => new SqlParameter(name, SqlDbType.NVarChar, -1) { Value = s },
        byte[] b => new SqlParameter(name, SqlDbType.VarBinary, -1) { Value = b },
        _ => new SqlParameter(name, value),
    };
}
