using GuideAntsApi.DataModel.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace GuideAntsApi.DatabaseCopy;

public static class CopyPlanBuilder
{
    private static readonly HashSet<string> SupportedStoreTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "text", "character varying", "uuid", "timestamp with time zone", "boolean", "smallint", "integer", "bigint",
        "numeric", "real", "double precision", "bytea", "vector",
    };

    public static CopyPlan Build(IModel sqlServerModel, IModel postgresModel)
    {
        var relational = postgresModel.GetRelationalModel();
        var edges = new List<ForeignKeyEdge>();
        var columnEdges = new Dictionary<string, List<(string Edge, IReadOnlyList<string> Columns)>>(StringComparer.Ordinal);

        foreach (var table in relational.Tables)
        {
            foreach (var fk in table.ForeignKeyConstraints)
            {
                var name = $"{table.Name}/{fk.Name}";
                edges.Add(new ForeignKeyEdge(name, table.Name, fk.PrincipalTable.Name, fk.Columns.All(c => c.IsNullable)));
                if (!columnEdges.TryGetValue(table.Name, out var list))
                {
                    columnEdges[table.Name] = list = [];
                }

                list.Add((name, fk.Columns.Select(c => c.Name).ToList()));
            }
        }

        var order = ForeignKeyOrder.Compute(relational.Tables.Select(t => t.Name).ToList(), edges);
        var byName = relational.Tables.ToDictionary(t => t.Name, StringComparer.Ordinal);
        var tables = new List<CopyTable>();

        foreach (var tableName in order.Tables)
        {
            var table = byName[tableName];
            var deferredColumns = columnEdges.GetValueOrDefault(tableName, [])
                .Where(e => order.DeferredForeignKeys.Contains(e.Edge))
                .SelectMany(e => e.Columns)
                .ToHashSet(StringComparer.Ordinal);
            tables.Add(BuildTable(table, sqlServerModel, deferredColumns));
        }

        return new CopyPlan(tables);
    }

    private static CopyTable BuildTable(ITable table, IModel sqlServerModel, HashSet<string> deferredColumns)
    {
        var entityName = table.EntityTypeMappings.First().TypeBase.Name;
        var sqlEntity = sqlServerModel.FindEntityType(entityName)
            ?? throw new InvalidOperationException($"{table.Name}: entity {entityName} is not in the SQL Server model.");
        var sqlTableName = sqlEntity.GetTableName()!;
        var sqlSchema = sqlEntity.GetSchema() ?? sqlServerModel.GetDefaultSchema() ?? "dbo";
        var sqlStore = StoreObjectIdentifier.Table(sqlTableName, sqlEntity.GetSchema());
        var keyColumns = table.PrimaryKey?.Columns.Select(c => c.Name).ToHashSet(StringComparer.Ordinal) ?? [];

        var columns = new List<CopyColumn>();
        foreach (var column in table.Columns)
        {
            var property = column.PropertyMappings.First().Property;
            if (property.IsConcurrencyToken && property.ValueGenerated == Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.OnAddOrUpdate)
            {
                continue; // row version: Postgres assigns its own (xmin)
            }

            if (column.ComputedColumnSql is not null)
            {
                continue;
            }

            var storeType = column.StoreType;
            if (!SupportedStoreTypes.Contains(storeType.Split('(')[0].Trim()))
            {
                throw new UnsupportedColumnException(table.Name, column.Name, storeType);
            }

            var sqlProperty = sqlEntity.FindProperty(property.Name)
                ?? throw new InvalidOperationException($"{table.Name}.{column.Name}: property {property.Name} is not in the SQL Server model.");
            var sqlColumn = sqlProperty.GetColumnName(sqlStore)
                ?? throw new InvalidOperationException($"{table.Name}.{column.Name}: property {property.Name} has no SQL Server column.");
            var isVector = storeType.StartsWith("vector", StringComparison.OrdinalIgnoreCase);

            columns.Add(new CopyColumn(
                sqlColumn,
                isVector ? $"CAST([{sqlColumn}] AS nvarchar(max))" : $"[{sqlColumn}]",
                column.Name,
                storeType,
                keyColumns.Contains(column.Name),
                deferredColumns.Contains(column.Name),
                new ColumnConversion(
                    isVector ? null : ConverterOf(sqlProperty),
                    ConverterOf(property),
                    storeType,
                    sqlServerValueIsVectorJson: isVector)));
        }

        return new CopyTable(sqlSchema, sqlTableName, table.Schema ?? "public", table.Name, columns);
    }

    private static ValueConverter? ConverterOf(IProperty property)
        => property.GetValueConverter() ?? property.GetTypeMapping().Converter;
}
