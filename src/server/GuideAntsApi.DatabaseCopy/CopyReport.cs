namespace GuideAntsApi.DatabaseCopy;

public static class CopyReport
{
    public static void Write(TextWriter output, CopyOutcome outcome, PreflightResult preflight, TimeSpan elapsed)
    {
        foreach (var table in outcome.Tables.Where(t => t.Verification is not null))
        {
            var v = table.Verification!;
            output.WriteLine(v.Matches
                ? $"  {table.Table}: {v.SourceRows} rows, matches"
                : $"  {table.Table}: {v.SourceRows} rows in SQL Server, {v.TargetRows} in Postgres; {v.Missing} missing, {v.Extra} extra, {v.Different} different (for example {string.Join(", ", v.ExampleKeys)})");
        }

        var entries = outcome.Changes.Entries;
        output.WriteLine(entries.Count == 0 ? "Values changed on purpose: none" : "Values changed on purpose:");
        foreach (var e in entries)
        {
            output.WriteLine($"  {e.Table}.{e.Column}: " + e.Kind switch
            {
                ChangeKind.DateCutToMicroseconds => $"{e.Values} {Plural(e.Values, "date", "dates")} cut to whole microseconds",
                ChangeKind.NulReplaced => $"{e.Values} {Plural(e.Values, "value", "values")} with NUL characters replaced by U+FFFD",
                _ => $"{e.Values} {Plural(e.Values, "value", "values")} with broken characters (lone surrogates) replaced by U+FFFD",
            });
        }

        if (preflight.SqlServerTablesOutsideModel.Count > 0)
        {
            output.WriteLine($"Skipped (not part of the GuideAnts data model): {string.Join(", ", preflight.SqlServerTablesOutsideModel)}");
        }

        if (!outcome.Succeeded)
        {
            return;
        }

        output.WriteLine($"Copied and verified {outcome.Tables.Count} tables ({outcome.Tables.Sum(t => t.RowsCopied)} rows) in {elapsed.TotalSeconds:0.0}s.");
        output.WriteLine("Next steps:");
        output.WriteLine("  - Switch the install to Postgres: ./start_macos.sh --db postgres (or start_linux.sh / start_windows.cmd --db postgres), or set Database:Provider=Postgres and the Postgres connection string for a developer setup.");
        output.WriteLine("  - Keep the same SettingsSecrets and the same file storage (FileStorage:Path or the Docker volume): encrypted settings and files depend on them.");
        output.WriteLine("  - The SQL Server database is unchanged; switch back any time.");
    }

    private static string Plural(long n, string one, string many) => n == 1 ? one : many;
}
