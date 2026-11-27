using GuideAntsApi.DatabaseParity.Tests.Infrastructure;
using Npgsql;

namespace GuideAntsApi.DatabaseParity.Tests.DatabaseCopy;

/// <summary>Fresh Postgres targets for copy tests. Capitals and a hyphen on purpose: Postgres names are case-sensitive once quoted.</summary>
public static class CopyTestTargets
{
    public static string NewTargetConnectionString()
        => new NpgsqlConnectionStringBuilder(
            ParityAssembly.Databases.PostgresConnectionStringFor($"Copy-Target_{Guid.NewGuid():N}"))
        {
            Pooling = false,
        }.ConnectionString;

    public static async Task<long> CountAsync(string postgresConnectionString, string table)
    {
        await using var connection = new NpgsqlConnection(postgresConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM \"{table}\"", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    public static async Task<bool> DatabaseExistsAsync(string postgresConnectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(postgresConnectionString);
        var name = builder.Database;
        builder.Database = "postgres";
        builder.Pooling = false;
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @name", connection);
        command.Parameters.AddWithValue("name", name!);
        return await command.ExecuteScalarAsync() is not null;
    }
}
