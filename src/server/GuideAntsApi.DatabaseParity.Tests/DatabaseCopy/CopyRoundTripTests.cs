using FluentAssertions;
using GuideAntsApi.DatabaseCopy;
using GuideAntsApi.DatabaseParity.Tests.Infrastructure;
using GuideAntsApi.DataModel.Database;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GuideAntsApi.DatabaseParity.Tests.DatabaseCopy;

[TestClass]
public sealed class CopyRoundTripTests
{
    private static async Task<(int Exit, string Output)> CopyAsync(
        string target, bool replace = false, CopyHooks? hooks = null, CancellationToken ct = default)
    {
        await CopySource.EnsureAsync();
        SqlConnection.ClearAllPools();
        NpgsqlConnection.ClearAllPools();
        var args = replace
            ? new[] { "--source", CopySource.ConnectionString, "--target", target, "--replace" }
            : new[] { "--source", CopySource.ConnectionString, "--target", target };
        var output = new StringWriter();
        var exit = await CopyCommand.RunAsync(args, output, hooks ?? CopyHooks.None, ct);
        return (exit, output.ToString());
    }

    private static async Task<long> SqlServerCountAsync(CopyTable table)
    {
        await using var connection = new SqlConnection(CopySource.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand($"SELECT COUNT_BIG(*) FROM [{table.SqlServerSchema}].[{table.SqlServerName}]", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<Dictionary<string, long>> PostgresCountsAsync(string target)
    {
        var counts = new Dictionary<string, long>();
        foreach (var table in CopySource.Plan.Tables)
        {
            counts[table.PostgresName] = await CopyTestTargets.CountAsync(target, table.PostgresName);
        }

        return counts;
    }

    private static CopyHooks FailOnProjects => new()
    {
        AfterWipe = async (connection, ct) =>
        {
            await using var command = new NpgsqlCommand("ALTER TABLE \"Projects\" ADD CONSTRAINT copy_test_reject CHECK (false) NOT VALID", connection);
            await command.ExecuteNonQueryAsync(ct);
        },
    };

    [TestMethod]
    public async Task Copies_every_table_and_the_app_reads_the_same_data_on_postgres()
    {
        var seed = await CopySource.EnsureAsync();
        var target = CopyTestTargets.NewTargetConnectionString();

        var (exit, output) = await CopyAsync(target);

        exit.Should().Be(ExitCodes.Success, output);
        foreach (var table in CopySource.Plan.Tables)
        {
            (await CopyTestTargets.CountAsync(target, table.PostgresName)).Should().Be(await SqlServerCountAsync(table), table.PostgresName);
        }

        await using var postgres = ParityDatabases.CreateContext(DatabaseProvider.Postgres, target);
        await using var sqlServer = ParityDatabases.CreateContext(DatabaseProvider.SqlServer, CopySource.ConnectionString);

        (await postgres.PublishedGuides.FindAsync(seed.ValuesKey("PublishedGuides")))!.ShowSpeechToText.Should().BeFalse();
        (await postgres.NotebookConversations.FindAsync(seed.ValuesKey("NotebookConversations")))!.Title
            .Should().Be("Trip � notes � end \U0001F9F3");
        (await postgres.NotebookConversationMessages.FindAsync(seed.ValuesKey("NotebookConversationMessages")))!.Content
            .Should().Be("before�after");
        (await postgres.Projects.FindAsync(seed.ValuesKey("Projects")))!.Created.Ticks
            .Should().Be(new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc).AddTicks(1234560).Ticks);
        (await postgres.ConversationLocks.FindAsync(seed.ValuesKey("ConversationLocks")))!.ExpiresAt.Should().Be(DateTime.MaxValue);

        var chunkKey = seed.ValuesKey("DocumentChunks");
        var fromSqlServer = (await sqlServer.DocumentChunks.FindAsync(chunkKey))!.Embedding;
        var fromPostgres = (await postgres.DocumentChunks.FindAsync(chunkKey))!.Embedding;
        fromPostgres.Select(BitConverter.SingleToInt32Bits).Should().Equal(fromSqlServer.Select(BitConverter.SingleToInt32Bits));

        (await postgres.Projects.FindAsync(seed.ValuesKey("Projects")))!.HomePageContentFileId
            .Should().Be((await sqlServer.Projects.FindAsync(seed.ValuesKey("Projects")))!.HomePageContentFileId).And.NotBeNull();
        (await postgres.Notebooks.FindAsync(seed.ValuesKey("Notebooks")))!.HomePageConversationId
            .Should().Be((await sqlServer.Notebooks.FindAsync(seed.ValuesKey("Notebooks")))!.HomePageConversationId).And.NotBeNull();
    }

    [TestMethod]
    public async Task Replace_copies_over_a_target_that_has_data()
    {
        var target = CopyTestTargets.NewTargetConnectionString();
        (await CopyAsync(target)).Exit.Should().Be(ExitCodes.Success);

        var (exit, output) = await CopyAsync(target, replace: true);

        exit.Should().Be(ExitCodes.Success, output);
        foreach (var table in CopySource.Plan.Tables)
        {
            (await CopyTestTargets.CountAsync(target, table.PostgresName)).Should().Be(await SqlServerCountAsync(table), table.PostgresName);
        }
    }

    [TestMethod]
    public async Task A_rejected_row_rolls_back_everything_including_the_wipe()
    {
        var target = CopyTestTargets.NewTargetConnectionString();
        (await CopyAsync(target)).Exit.Should().Be(ExitCodes.Success);
        var before = await PostgresCountsAsync(target);

        var (exit, output) = await CopyAsync(target, replace: true, hooks: FailOnProjects);

        exit.Should().Be(ExitCodes.Failed);
        output.Should().Contain("Projects").And.Contain("copy_test_reject").And.Contain("is as it was before this run");
        (await PostgresCountsAsync(target)).Should().Equal(before);
    }

    [TestMethod]
    public async Task A_failure_on_a_new_target_says_to_rerun_with_replace()
    {
        var target = CopyTestTargets.NewTargetConnectionString();

        var (exit, output) = await CopyAsync(target, hooks: FailOnProjects);

        exit.Should().Be(ExitCodes.Failed);
        output.Should().Contain("Rerun with --replace");
        (await CopyAsync(target, replace: true)).Exit.Should().Be(ExitCodes.Success);
    }

    [TestMethod]
    public async Task Cancelling_partway_rolls_back()
    {
        var target = CopyTestTargets.NewTargetConnectionString();
        (await CopyAsync(target)).Exit.Should().Be(ExitCodes.Success);
        var before = await PostgresCountsAsync(target);
        using var cancellation = new CancellationTokenSource();
        var hooks = new CopyHooks { AfterWipe = (_, _) => { cancellation.Cancel(); return Task.CompletedTask; } };

        var (exit, output) = await CopyAsync(target, replace: true, hooks: hooks, ct: cancellation.Token);

        exit.Should().Be(ExitCodes.Failed);
        output.Should().Contain("The copy was cancelled");
        (await PostgresCountsAsync(target)).Should().Equal(before);
    }
}
