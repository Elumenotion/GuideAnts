using Microsoft.Data.SqlClient;
using Npgsql;

namespace GuideAntsApi.DatabaseCopy;

/// <param name="SourceConnectionString">SQL Server, read only. Normalized: pooling off, application name set.</param>
/// <param name="TargetConnectionString">Postgres. Normalized the same way.</param>
public sealed record CopyArguments(string SourceConnectionString, string TargetConnectionString, bool Replace);

public sealed record CopyArgumentsResult(CopyArguments? Arguments, string? Error, bool HelpRequested);

public static class CopyArgumentsParser
{
    public const string ApplicationName = "GuideAnts database copy";

    public const string Usage = """
        Copies a GuideAnts SQL Server database into Postgres. SQL Server is only read.
        Stop the app first: the command refuses when anything else is connected to either database.

        Usage:
          dotnet run --project GuideAntsApi.DatabaseCopy -- --source "<SQL Server connection string>" --target "<Postgres connection string>" [--replace]

          --source   the SQL Server database to read (required)
          --target   the Postgres database to fill; created if missing (required)
          --replace  bring the target up to date and empty every GuideAnts table before copying
          --help     show this text

        Exit codes: 0 copied and verified, 1 bad arguments, 2 refused (nothing written), 3 failed (rolled back).
        """;

    public static CopyArgumentsResult Parse(IReadOnlyList<string> args)
    {
        string? source = null, target = null;
        var replace = false;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--help":
                case "-h":
                    return new CopyArgumentsResult(null, null, true);
                case "--replace":
                    replace = true;
                    break;
                case "--source":
                case "--target":
                    if (i + 1 >= args.Count)
                    {
                        return Fail($"{arg} needs a value.");
                    }
                    if ((arg == "--source" ? source : target) is not null)
                    {
                        return Fail($"{arg} was given more than once.");
                    }
                    if (arg == "--source") source = args[++i]; else target = args[++i];
                    break;
                default:
                    return Fail($"Unknown argument '{arg}'.");
            }
        }

        if (source is null) return Fail("--source is required.");
        if (target is null) return Fail("--target is required.");

        SqlConnectionStringBuilder sql;
        try
        {
            sql = new SqlConnectionStringBuilder(source);
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            return Fail($"--source is not a SQL Server connection string: {e.Message}");
        }

        NpgsqlConnectionStringBuilder pg;
        try
        {
            pg = new NpgsqlConnectionStringBuilder(target);
            if (string.IsNullOrWhiteSpace(pg.Host))
            {
                return Fail("--target is not a Postgres connection string: it has no Host.");
            }
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            return Fail($"--target is not a Postgres connection string: {e.Message}");
        }

        if (string.IsNullOrWhiteSpace(sql.InitialCatalog)) return Fail("--source must name a database (Initial Catalog).");
        if (string.IsNullOrWhiteSpace(pg.Database)) return Fail("--target must name a database (Database).");

        sql.Pooling = false;
        sql.ApplicationName = ApplicationName;
        pg.Pooling = false;
        pg.ApplicationName = ApplicationName;

        return new CopyArgumentsResult(new CopyArguments(sql.ConnectionString, pg.ConnectionString, replace), null, false);
    }

    private static CopyArgumentsResult Fail(string error) => new(null, error, false);
}
