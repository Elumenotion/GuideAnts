using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace GuideAntsApi.DatabaseCopy;

public static class CopyModels
{
    /// <summary>Both providers' design-time models. Nothing connects: only the model is built.</summary>
    public static (IModel SqlServer, IModel Postgres) Load(string sqlServerConnectionString, string postgresConnectionString)
        => (ModelOf(DatabaseProvider.SqlServer, sqlServerConnectionString), ModelOf(DatabaseProvider.Postgres, postgresConnectionString));

    private static IModel ModelOf(DatabaseProvider provider, string connectionString)
    {
        var builder = new DbContextOptionsBuilder<ApplicationDbContext>();
        ApplicationDbContextOptions.Configure(
            builder, provider, connectionString,
            new DbProviderTuning(60, UseVectorSearch: true, ExplicitSingleQuery: true, RetryOnFailure: false));
        using var context = new ApplicationDbContext(builder.Options);
        return context.GetService<IDesignTimeModel>().Model;
    }
}
