using System.Diagnostics;
using GuideAntsApi.DataModel.Database;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Pgvector.Npgsql;

namespace GuideAntsApi.DatabaseCopy;

public static class CopyRunner
{
    public static async Task<CopyOutcome> RunAsync(
        CopyArguments arguments, CopyPlan plan, PreflightResult preflight, TextWriter output, CopyHooks hooks, CancellationToken ct)
    {
        var changes = new ChangeCounts();
        var results = new List<TableResult>();
        var current = "(setup)";
        try
        {
            // Outside the transaction: CREATE DATABASE can't run in one, and the migrations are the target's schema.
            await Task.Run(() => PostgresDatabaseInitializer.EnsureDatabaseAndMigrate(arguments.TargetConnectionString, NullLogger.Instance), ct);

            await using var source = new SqlConnection(arguments.SourceConnectionString);
            await source.OpenAsync(ct);

            var dataSourceBuilder = new NpgsqlDataSourceBuilder(arguments.TargetConnectionString);
            dataSourceBuilder.UseVector();
            await using var dataSource = dataSourceBuilder.Build();
            await using var target = await dataSource.OpenConnectionAsync(ct);
            await using var transaction = await target.BeginTransactionAsync(ct);

            current = "(emptying the target)";
            var allTables = string.Join(", ", plan.Tables.Select(t => $"\"{t.PostgresSchema}\".\"{t.PostgresName}\""));
            await using (var truncate = new NpgsqlCommand($"TRUNCATE TABLE {allTables}", target, transaction))
            {
                await truncate.ExecuteNonQueryAsync(ct);
            }

            if (hooks.AfterWipe is not null)
            {
                await hooks.AfterWipe(target, ct);
            }

            ct.ThrowIfCancellationRequested();

            var deferred = new DeferredValues();
            foreach (var table in plan.Tables)
            {
                current = table.PostgresName;
                var clock = Stopwatch.StartNew();
                var rows = await TableCopier.CopyAsync(source, target, table, changes, deferred, ct);
                results.Add(new TableResult(table.PostgresName, rows));
                await output.WriteLineAsync($"  {table.PostgresName}: {rows} rows copied ({clock.Elapsed.TotalSeconds:0.0}s)");
            }

            current = "(filling in the foreign keys held back)";
            await deferred.ApplyAsync(target, ct);

            if (hooks.BeforeVerify is not null)
            {
                await hooks.BeforeVerify(target, ct);
            }

            for (var i = 0; i < results.Count; i++)
            {
                current = results[i].Table;
                var verification = await CopyVerifier.VerifyAsync(source, target, plan.Tables[i], ct);
                results[i] = results[i] with { Verification = verification };
            }

            var differing = results.Count(r => r.Verification is { Matches: false });
            if (differing > 0)
            {
                return new CopyOutcome(false, results, changes,
                    $"Verification failed: {differing} table(s) differ. Nothing was committed. {RollbackTail(preflight)}");
            }

            await transaction.CommitAsync(ct);
            return new CopyOutcome(true, results, changes, null);
        }
        catch (Exception e)
        {
            return new CopyOutcome(false, results, changes, FailureMessage(e, current, preflight, ct));
        }
    }

    private static string FailureMessage(Exception e, string current, PreflightResult preflight, CancellationToken ct)
    {
        var reason = e switch
        {
            _ when ct.IsCancellationRequested || e is OperationCanceledException => "The copy was cancelled.",
            PostgresException pg => $"Postgres rejected a row in {pg.TableName ?? current}: {pg.MessageText} (constraint {pg.ConstraintName ?? "none"}). {pg.Detail}".TrimEnd(),
            _ => $"The copy failed while copying {current}: {e.Message}",
        };

        return $"{reason} Nothing was committed. {RollbackTail(preflight)}";
    }

    private static string RollbackTail(PreflightResult preflight)
        => preflight.Target == TargetState.HasGuideAntsTables
            ? "The Postgres database is as it was before this run."
            : "The Postgres database now has the GuideAnts tables but none of the copied data. Rerun with --replace.";
}
