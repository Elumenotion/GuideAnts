using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Database;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GuideAntsApi.DatabaseCopy;

public enum TargetState
{
    DatabaseMissing,
    NoGuideAntsTables,
    HasGuideAntsTables,
}

public sealed record PreflightResult(
    string? Refusal,
    TargetState Target,
    IReadOnlyList<string> SqlServerTablesOutsideModel,
    IReadOnlyList<string> Warnings);

/// <summary>Read-only checks that run before anything is written, in the order the design lists them.</summary>
public static class Preflight
{
    private const string MaintenanceDatabase = "postgres";

    public static async Task<PreflightResult> RunAsync(CopyArguments arguments, CopyPlan plan, CancellationToken ct)
    {
        var warnings = new List<string>();
        var outside = new List<string>();
        var sqlBuilder = new SqlConnectionStringBuilder(arguments.SourceConnectionString);
        var pgBuilder = new NpgsqlConnectionStringBuilder(arguments.TargetConnectionString);
        var targetDatabase = pgBuilder.Database!;

        PreflightResult Refuse(string message, TargetState target = TargetState.DatabaseMissing)
            => new(message, target, outside, warnings);

        // 1 and 2. SQL Server: open it (the first connection), then look for anyone else on it.
        try
        {
            await using var connection = new SqlConnection(arguments.SourceConnectionString);
            await connection.OpenAsync(ct);
            var (others, canSeeOthers) = await SessionCheck.SqlServerAsync(connection, ct);
            if (!canSeeOthers)
            {
                warnings.Add("Couldn't check for other connections to SQL Server: the login lacks VIEW SERVER STATE. Make sure the app is stopped.");
            }

            if (others.Count > 0)
            {
                return Refuse(SessionRefusal("SQL Server", others));
            }

            await using var tables = new SqlCommand(
                "SELECT name FROM sys.tables WHERE schema_id = SCHEMA_ID('dbo') ORDER BY name", connection);
            await using var reader = await tables.ExecuteReaderAsync(ct);
            var inModel = plan.Tables.Select(t => t.SqlServerName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            while (await reader.ReadAsync(ct))
            {
                var name = reader.GetString(0);
                if (name != "__EFMigrationsHistory" && !inModel.Contains(name))
                {
                    outside.Add(name);
                }
            }
        }
        catch (SqlException e)
        {
            return Refuse($"Can't open the SQL Server database '{sqlBuilder.InitialCatalog}': {e.Message}");
        }

        // 3 and 4. SQL Server migrations (read only).
        await using (var sqlContext = NewContext(DatabaseProvider.SqlServer, arguments.SourceConnectionString))
        {
            var pending = (await sqlContext.Database.GetPendingMigrationsAsync(ct)).ToList();
            if (pending.Count > 0)
            {
                return Refuse($"The SQL Server database is missing {pending.Count} migration(s) this version knows about. Start the app on SQL Server once with this version so it applies them, then rerun.");
            }

            var unknown = await UnknownAppliedAsync(sqlContext, ct);
            if (unknown.Count > 0)
            {
                return Refuse($"The SQL Server database has migrations this version doesn't know ({string.Join(", ", unknown)}). Run the copy from the app version that added them.");
            }
        }

        // 5. The Postgres server, through the maintenance database.
        var maintenance = new NpgsqlConnectionStringBuilder(arguments.TargetConnectionString) { Database = MaintenanceDatabase };
        bool exists;
        try
        {
            await using var connection = new NpgsqlConnection(maintenance.ConnectionString);
            await connection.OpenAsync(ct);

            await using (var version = new NpgsqlCommand("SHOW server_version_num", connection))
            {
                var versionNum = Convert.ToString(await version.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
                try
                {
                    PostgresDatabaseInitializer.EnsureSupportedServerVersion(versionNum, connection.ServerVersion);
                }
                catch (InvalidOperationException e)
                {
                    return Refuse(e.Message);
                }
            }

            await using (var existsCommand = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @name", connection))
            {
                existsCommand.Parameters.AddWithValue("name", targetDatabase);
                exists = await existsCommand.ExecuteScalarAsync(ct) is not null;
            }

            // 6a. Anyone else on the target, checked first.
            if (exists)
            {
                var others = await SessionCheck.PostgresAsync(connection, targetDatabase, ct);
                if (others.Count > 0)
                {
                    return Refuse(SessionRefusal("Postgres", others), TargetState.HasGuideAntsTables);
                }
            }
        }
        catch (NpgsqlException e)
        {
            return Refuse($"Can't reach the Postgres server at '{maintenance.Host}': {e.Message}");
        }

        if (!exists)
        {
            return new PreflightResult(null, TargetState.DatabaseMissing, outside, warnings);
        }

        // 6b and 6c. Migrations and tables of the existing target.
        await using var pgContext = NewContext(DatabaseProvider.Postgres, arguments.TargetConnectionString);
        var unknownPg = await UnknownAppliedAsync(pgContext, ct);
        if (unknownPg.Count > 0)
        {
            return Refuse($"The Postgres database has migrations this version doesn't know ({string.Join(", ", unknownPg)}). Run the copy from the app version that added them.", TargetState.HasGuideAntsTables);
        }

        var hasTables = await HasGuideAntsTablesAsync(arguments.TargetConnectionString, plan, ct);
        if (hasTables && !arguments.Replace)
        {
            return Refuse($"The Postgres database '{targetDatabase}' already has GuideAnts tables. Rerun with --replace to empty it and copy over it, or point --target at a new database.", TargetState.HasGuideAntsTables);
        }

        return new PreflightResult(null, hasTables ? TargetState.HasGuideAntsTables : TargetState.NoGuideAntsTables, outside, warnings);
    }

    private static ApplicationDbContext NewContext(DatabaseProvider provider, string connectionString)
    {
        var builder = new DbContextOptionsBuilder<ApplicationDbContext>();
        ApplicationDbContextOptions.Configure(
            builder, provider, connectionString,
            new DbProviderTuning(60, UseVectorSearch: true, ExplicitSingleQuery: true, RetryOnFailure: false));
        return new ApplicationDbContext(builder.Options);
    }

    private static async Task<List<string>> UnknownAppliedAsync(ApplicationDbContext context, CancellationToken ct)
    {
        var known = context.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        return (await context.Database.GetAppliedMigrationsAsync(ct)).Where(m => !known.Contains(m)).ToList();
    }

    private static async Task<bool> HasGuideAntsTablesAsync(string connectionString, CopyPlan plan, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE'", connection);
        var names = plan.Tables.Select(t => t.PostgresName).Append("__EFMigrationsHistory").ToHashSet(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (names.Contains(reader.GetString(0)))
            {
                return true;
            }
        }

        return false;
    }

    private static string SessionRefusal(string database, IReadOnlyList<ConnectedSession> sessions)
        => $"Other programs are connected to the {database} database. Close them (stop the app), then rerun:"
           + string.Concat(sessions.Select(s => $"{Environment.NewLine}  - {s}"));
}
