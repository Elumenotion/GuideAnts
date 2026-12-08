using FluentAssertions;
using GuideAntsApi.DatabaseCopy;
using GuideAntsApi.DatabaseParity.Tests.Infrastructure;
using GuideAntsApi.DataModel.Database;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace GuideAntsApi.DatabaseParity.Tests.DatabaseCopy;

[TestClass]
public sealed class CopyRefusalTests
{
    private const string Intruder = "copy-test-intruder";

    private static string[] Args(string target, bool replace = false)
        => replace
            ? ["--source", CopySource.ConnectionString, "--target", target, "--replace"]
            : ["--source", CopySource.ConnectionString, "--target", target];

    private static async Task<(int Exit, string Output)> RunAsync(string target, bool replace = false)
    {
        await CopySource.EnsureAsync();
        SqlConnection.ClearAllPools();
        NpgsqlConnection.ClearAllPools();
        var output = new StringWriter();
        var exit = await CopyCommand.RunAsync(Args(target, replace), output, CopyHooks.None, CancellationToken.None);
        return (exit, output.ToString());
    }

    private static async Task ExecuteSqlServerAsync(string sql, string? connectionString = null)
    {
        await using var connection = new SqlConnection(connectionString ?? CopySource.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task ExecutePostgresAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task CreateTargetDatabaseAsync(string target)
    {
        var builder = new NpgsqlConnectionStringBuilder(target);
        var name = builder.Database!;
        builder.Database = "postgres";
        await ExecutePostgresAsync(builder.ConnectionString, $"CREATE DATABASE \"{name}\"");
    }

    [TestMethod]
    public async Task Refuses_when_another_program_is_connected_to_sql_server()
    {
        await CopySource.EnsureAsync();
        var target = CopyTestTargets.NewTargetConnectionString();
        var intruder = new SqlConnectionStringBuilder(CopySource.ConnectionString) { ApplicationName = Intruder }.ConnectionString;
        await using (var connection = new SqlConnection(intruder))
        {
            await connection.OpenAsync();
            var (exit, output) = await RunAsync(target);
            exit.Should().Be(ExitCodes.Refused);
            output.Should().Contain(Intruder);
        }

        (await CopyTestTargets.DatabaseExistsAsync(target)).Should().BeFalse();
    }

    [TestMethod]
    public async Task Refuses_when_another_program_is_connected_to_postgres()
    {
        await CopySource.EnsureAsync();
        var target = CopyTestTargets.NewTargetConnectionString();
        await CreateTargetDatabaseAsync(target);
        var intruder = new NpgsqlConnectionStringBuilder(target) { ApplicationName = Intruder }.ConnectionString;
        await using var connection = new NpgsqlConnection(intruder);
        await connection.OpenAsync();

        var (exit, output) = await RunAsync(target);

        exit.Should().Be(ExitCodes.Refused);
        output.Should().Contain(Intruder);
    }

    [TestMethod]
    public async Task Refuses_a_sql_server_database_with_a_pending_migration()
    {
        await CopySource.EnsureAsync();
        string last;
        await using (var connection = new SqlConnection(CopySource.ConnectionString))
        {
            await connection.OpenAsync();
            await using var read = new SqlCommand("SELECT TOP 1 [MigrationId] + '|' + [ProductVersion] FROM [__EFMigrationsHistory] ORDER BY [MigrationId] DESC", connection);
            last = (string)(await read.ExecuteScalarAsync())!;
        }

        var parts = last.Split('|');
        await ExecuteSqlServerAsync($"DELETE FROM [__EFMigrationsHistory] WHERE [MigrationId] = '{parts[0]}'");
        try
        {
            var target = CopyTestTargets.NewTargetConnectionString();
            var (exit, output) = await RunAsync(target);
            exit.Should().Be(ExitCodes.Refused);
            output.Should().Contain("missing 1 migration(s)");
            (await CopyTestTargets.DatabaseExistsAsync(target)).Should().BeFalse();
        }
        finally
        {
            await ExecuteSqlServerAsync($"INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion]) VALUES ('{parts[0]}', '{parts[1]}')");
        }
    }

    [TestMethod]
    public async Task Refuses_a_sql_server_database_newer_than_this_version()
    {
        await CopySource.EnsureAsync();
        const string future = "29991231000000_FromTheFuture";
        await ExecuteSqlServerAsync($"INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion]) VALUES ('{future}', '9.0.11')");
        try
        {
            var (exit, output) = await RunAsync(CopyTestTargets.NewTargetConnectionString());
            exit.Should().Be(ExitCodes.Refused);
            output.Should().Contain(future);
        }
        finally
        {
            await ExecuteSqlServerAsync($"DELETE FROM [__EFMigrationsHistory] WHERE [MigrationId] = '{future}'");
        }
    }

    [TestMethod]
    public async Task Refuses_a_target_with_guideants_tables_without_replace()
    {
        await CopySource.EnsureAsync();
        var target = CopyTestTargets.NewTargetConnectionString();
        PostgresDatabaseInitializer.EnsureDatabaseAndMigrate(target, NullLogger.Instance);
        var before = await CopyTestTargets.CountAsync(target, "Tools");

        var (exit, output) = await RunAsync(target);

        exit.Should().Be(ExitCodes.Refused);
        output.Should().Contain("--replace");
        (await CopyTestTargets.CountAsync(target, "Tools")).Should().Be(before);
    }

    [TestMethod]
    public async Task Refuses_a_postgres_target_newer_than_this_version_even_with_replace()
    {
        await CopySource.EnsureAsync();
        var target = CopyTestTargets.NewTargetConnectionString();
        PostgresDatabaseInitializer.EnsureDatabaseAndMigrate(target, NullLogger.Instance);
        await ExecutePostgresAsync(target, "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ('29991231000000_FromTheFuture', '9.0.4')");

        var (exit, output) = await RunAsync(target, replace: true);

        exit.Should().Be(ExitCodes.Refused);
        output.Should().Contain("29991231000000_FromTheFuture");
    }

    [TestMethod]
    public async Task An_existing_empty_database_counts_as_new()
    {
        await CopySource.EnsureAsync();
        var target = CopyTestTargets.NewTargetConnectionString();
        await CreateTargetDatabaseAsync(target);
        var arguments = CopyArgumentsParser.Parse(Args(target)).Arguments!;
        SqlConnection.ClearAllPools();

        var result = await Preflight.RunAsync(arguments, CopySource.Plan, CancellationToken.None);

        result.Refusal.Should().BeNull();
        result.Target.Should().Be(TargetState.NoGuideAntsTables);
    }

    [TestMethod]
    public async Task A_missing_database_is_reported_as_missing()
    {
        await CopySource.EnsureAsync();
        var arguments = CopyArgumentsParser.Parse(Args(CopyTestTargets.NewTargetConnectionString())).Arguments!;
        SqlConnection.ClearAllPools();

        var result = await Preflight.RunAsync(arguments, CopySource.Plan, CancellationToken.None);

        result.Refusal.Should().BeNull();
        result.Target.Should().Be(TargetState.DatabaseMissing);
    }

    [TestMethod]
    public async Task Lists_the_sql_server_tables_outside_the_model()
    {
        await CopySource.EnsureAsync();
        var arguments = CopyArgumentsParser.Parse(Args(CopyTestTargets.NewTargetConnectionString())).Arguments!;
        SqlConnection.ClearAllPools();

        var result = await Preflight.RunAsync(arguments, CopySource.Plan, CancellationToken.None);

        result.SqlServerTablesOutsideModel.Should().Contain("ApplicationSettingsBackup_20260414_ProviderRouting");
    }

    [TestMethod]
    public async Task Warns_when_the_login_cannot_see_other_sessions()
    {
        await CopySource.EnsureAsync();
        var database = new SqlConnectionStringBuilder(CopySource.ConnectionString).InitialCatalog;
        var admin = ParityAssembly.Databases.SqlServerConnectionStringFor("master");
        const string password = "Copy_reader_123";
        await ExecuteSqlServerAsync($"CREATE LOGIN copy_reader WITH PASSWORD = '{password}', CHECK_POLICY = OFF", admin);
        try
        {
            await ExecuteSqlServerAsync("CREATE USER copy_reader FOR LOGIN copy_reader; ALTER ROLE db_datareader ADD MEMBER copy_reader;");
            var source = new SqlConnectionStringBuilder(CopySource.ConnectionString) { UserID = "copy_reader", Password = password }.ConnectionString;
            var target = CopyTestTargets.NewTargetConnectionString();
            SqlConnection.ClearAllPools();
            var output = new StringWriter();

            var exit = await CopyCommand.RunAsync(["--source", source, "--target", target], output, CopyHooks.None, CancellationToken.None);

            exit.Should().Be(ExitCodes.Success);
            output.ToString().Should().Contain("lacks VIEW SERVER STATE");
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await ExecuteSqlServerAsync("DROP USER IF EXISTS copy_reader");
            await ExecuteSqlServerAsync("DROP LOGIN copy_reader", admin);
        }
    }
}
