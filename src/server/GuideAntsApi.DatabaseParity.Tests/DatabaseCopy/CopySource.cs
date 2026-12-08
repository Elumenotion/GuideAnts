using GuideAntsApi.DatabaseCopy;
using GuideAntsApi.DatabaseParity.Tests.Infrastructure;
using GuideAntsApi.DataModel.Database;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace GuideAntsApi.DatabaseParity.Tests.DatabaseCopy;

/// <summary>Keys of the two seeded rows in every table, by SQL Server table name.</summary>
public sealed record CopySeed(
    IReadOnlyDictionary<string, object[]> ValuesRowKeys,
    IReadOnlyDictionary<string, object[]> NullsRowKeys)
{
    public object[] ValuesKey(string table) => ValuesRowKeys[table];
}

/// <summary>
/// One SQL Server database, migrated and seeded once per test run, that every copy test reads (the command never writes to it).
/// </summary>
public static class CopySource
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static CopySeed? _seed;
    private static string? _connectionString;
    private static CopyPlan? _plan;
    private static IModel? _sqlServerModel;

    public static string ConnectionString => _connectionString ?? throw new InvalidOperationException("Call EnsureAsync first.");

    public static CopyPlan Plan => _plan ?? throw new InvalidOperationException("Call EnsureAsync first.");

    public static IModel SqlServerModel => _sqlServerModel ?? throw new InvalidOperationException("Call EnsureAsync first.");

    public static async Task<CopySeed> EnsureAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_seed is not null)
            {
                return _seed;
            }

            var connectionString = new SqlConnectionStringBuilder(
                ParityAssembly.Databases.SqlServerConnectionStringFor($"copy_source_{Guid.NewGuid():N}"))
            {
                Pooling = false,
            }.ConnectionString;

            await using (var context = ParityDatabases.CreateContext(DatabaseProvider.SqlServer, connectionString))
            {
                await context.Database.MigrateAsync();
            }

            var (sqlModel, postgresModel) = CopyModels.Load(connectionString, "Host=localhost;Database=unit");
            var plan = CopyPlanBuilder.Build(sqlModel, postgresModel);
            _seed = await CopySourceSeeder.SeedAsync(connectionString, sqlModel, plan);
            SqlConnection.ClearAllPools(); // migrating left a pooled session on the database, which the copy's session check would see
            _connectionString = connectionString;
            _plan = plan;
            _sqlServerModel = sqlModel;
            return _seed;
        }
        finally
        {
            Gate.Release();
        }
    }
}
