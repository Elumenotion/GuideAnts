using FluentAssertions;
using GuideAntsApi.DatabaseCopy;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace GuideAntsApi.DatabaseParity.Tests.DatabaseCopy;

[TestClass]
public sealed class CopyVerificationTests
{
    private static async Task<(int Exit, string Output)> CopyAsync(string target, CopyHooks? hooks = null)
    {
        await CopySource.EnsureAsync();
        SqlConnection.ClearAllPools();
        NpgsqlConnection.ClearAllPools();
        var output = new StringWriter();
        var exit = await CopyCommand.RunAsync(
            ["--source", CopySource.ConnectionString, "--target", target], output, hooks ?? CopyHooks.None, CancellationToken.None);
        return (exit, output.ToString());
    }

    [TestMethod]
    public async Task A_successful_copy_reports_every_table_as_matching_and_the_on_purpose_changes()
    {
        await CopySource.EnsureAsync();
        var (exit, output) = await CopyAsync(CopyTestTargets.NewTargetConnectionString());

        exit.Should().Be(ExitCodes.Success, output);
        var lines = output.Split(Environment.NewLine);
        foreach (var table in CopySource.Plan.Tables)
        {
            lines.Should().Contain(l => l.StartsWith($"  {table.PostgresName}: ") && l.EndsWith("matches"), table.PostgresName);
        }

        // A lone surrogate in SQL Server text is replaced by SqlClient itself when it reads the value, so the copy never
        // sees it and can't count it (the title still arrives as U+FFFD: see the round-trip test).
        output.Should().Contain("NotebookConversationMessages.Content: 1 value with NUL characters replaced by U+FFFD");
        output.Should().Contain("Projects.Created: 1 date cut to whole microseconds");
        output.Should().Contain("Skipped (not part of the GuideAnts data model): ApplicationSettingsBackup_20260414_ProviderRouting");
        output.Should().Contain("Copied and verified").And.Contain("Next steps:");
    }

    [TestMethod]
    public async Task A_difference_found_by_verification_rolls_back()
    {
        var target = CopyTestTargets.NewTargetConnectionString();
        var hooks = new CopyHooks
        {
            BeforeVerify = async (connection, ct) =>
            {
                await using var command = new NpgsqlCommand("UPDATE \"Projects\" SET \"Title\" = \"Title\" || '-tampered'", connection);
                await command.ExecuteNonQueryAsync(ct);
            },
        };

        var (exit, output) = await CopyAsync(target, hooks);

        exit.Should().Be(ExitCodes.Failed);
        output.Should().Contain("Verification failed: 1 table(s) differ");
        output.Split(Environment.NewLine).Should().Contain(l => l.StartsWith("  Projects: ") && l.Contains("different"));
        (await CopyTestTargets.CountAsync(target, "Projects")).Should().Be(0);
    }
}
