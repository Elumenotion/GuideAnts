using GuideAntsApi.DataModel.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace GuideAntsApi.DataModel;

public sealed class ApplicationDbContextDesignTimeFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    private const string SqlServerDefaultConnection =
        "Server=localhost,1434;Initial Catalog=guideants-dev-open-router-tests;User ID=sa;Password=YourStrong!Passw0rd;TrustServerCertificate=True";

    // Matches the local Postgres compose service (host port 5433). Generating migrations needs no connection.
    private const string PostgresDefaultConnection =
        "Host=localhost;Port=5433;Database=guideants-dev;Username=guideants;Password=YourStrong!Passw0rd";

    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var provider = ResolveProvider(args);
        var connectionString =
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
            ?? Environment.GetEnvironmentVariable("ConnectionStrings:DefaultConnection")
            ?? (provider == DatabaseProvider.Postgres ? PostgresDefaultConnection : SqlServerDefaultConnection);

        var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();
        ApplicationDbContextOptions.Configure(optionsBuilder, provider, connectionString, new DbProviderTuning(60, true, false));

        return new ApplicationDbContext(optionsBuilder.Options);
    }

    private static DatabaseProvider ResolveProvider(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--provider", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                return DatabaseProviderSettings.Parse(args[i + 1]);
            }
        }

        return DatabaseProviderSettings.FromEnvironment();
    }
}
