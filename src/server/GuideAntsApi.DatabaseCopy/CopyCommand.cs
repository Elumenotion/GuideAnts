namespace GuideAntsApi.DatabaseCopy;

public static class CopyCommand
{
    public static async Task<int> RunAsync(IReadOnlyList<string> args, TextWriter output, CopyHooks hooks, CancellationToken cancellationToken)
    {
        var parsed = CopyArgumentsParser.Parse(args);
        if (parsed.HelpRequested)
        {
            await output.WriteLineAsync(CopyArgumentsParser.Usage);
            return ExitCodes.Success;
        }

        if (parsed.Error is not null)
        {
            await output.WriteLineAsync(parsed.Error);
            await output.WriteLineAsync();
            await output.WriteLineAsync(CopyArgumentsParser.Usage);
            return ExitCodes.BadArguments;
        }

        var arguments = parsed.Arguments!;
        CopyPlan plan;
        PreflightResult preflight;
        try
        {
            var (sqlServerModel, postgresModel) = CopyModels.Load(arguments.SourceConnectionString, arguments.TargetConnectionString);
            plan = CopyPlanBuilder.Build(sqlServerModel, postgresModel);
            preflight = await Preflight.RunAsync(arguments, plan, cancellationToken);
        }
        catch (Exception e) when (e is UnsupportedColumnException or ForeignKeyCycleException)
        {
            await output.WriteLineAsync($"Refused: {e.Message}");
            return ExitCodes.Refused;
        }
        catch (Exception e)
        {
            // Nothing has been written yet, so any other failure here is a refusal, not a crash.
            await output.WriteLineAsync($"Refused: {(e is OperationCanceledException ? "The copy was cancelled before it started." : $"Unexpected error before anything was written: {e.Message}")}");
            return ExitCodes.Refused;
        }

        foreach (var warning in preflight.Warnings)
        {
            await output.WriteLineAsync($"Warning: {warning}");
        }

        if (preflight.Refusal is not null)
        {
            await output.WriteLineAsync($"Refused: {preflight.Refusal}");
            return ExitCodes.Refused;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var outcome = await CopyRunner.RunAsync(arguments, plan, preflight, output, hooks, cancellationToken);
        CopyReport.Write(output, outcome, preflight, clock.Elapsed);
        if (!outcome.Succeeded)
        {
            await output.WriteLineAsync($"Failed: {outcome.FailureMessage}");
            return ExitCodes.Failed;
        }

        return ExitCodes.Success;
    }
}
