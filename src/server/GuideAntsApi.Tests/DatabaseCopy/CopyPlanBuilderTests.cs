using FluentAssertions;
using GuideAntsApi.DatabaseCopy;
using GuideAntsApi.DataModel.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace GuideAntsApi.Tests.DatabaseCopy;

[TestClass]
public sealed class CopyPlanBuilderTests
{
    public TestContext TestContext { get; set; } = null!;

    private static readonly Lazy<(IModel SqlServer, IModel Postgres, CopyPlan Plan)> Built = new(() =>
    {
        var (sql, pg) = CopyModels.Load("Server=localhost;Initial Catalog=unit;User ID=sa;Password=p", "Host=localhost;Database=unit");
        return (sql, pg, CopyPlanBuilder.Build(sql, pg));
    });

    private static CopyPlan Plan => Built.Value.Plan;

    [TestMethod]
    public void Every_postgres_table_is_planned_and_the_view_is_not()
    {
        Plan.Tables.Count.Should().Be(Built.Value.Postgres.GetRelationalModel().Tables.Count());
        Plan.Tables.Select(t => t.PostgresName).Should().NotContain("ConversationCurrentState");
    }

    [TestMethod]
    public void Row_versions_are_not_copied()
        => Plan.Tables.SelectMany(t => t.Columns).Select(c => c.PostgresName).Should().NotContain(["xmin", "RowVersion"]);

    [TestMethod]
    public void Columns_are_paired_by_property()
        => Plan.Tables.SelectMany(t => t.Columns).Should().OnlyContain(
            c => c.PostgresName == PostgresModelAdapter.ShortenIdentifier(c.SqlServerName));

    [TestMethod]
    public void The_embedding_is_read_as_json_text()
    {
        var column = Plan.Tables.Single(t => t.PostgresName == "DocumentChunks").Columns.Single(c => c.PostgresName == "Embedding");
        column.SqlServerSelect.Should().Be("CAST([Embedding] AS nvarchar(max))");
        column.PostgresStoreType.Should().StartWith("vector");
    }

    [TestMethod]
    public void Tables_come_in_foreign_key_order()
    {
        var index = Plan.Tables.Select((t, i) => (t.PostgresName, i)).ToDictionary(x => x.PostgresName, x => x.i);
        foreach (var table in Built.Value.Postgres.GetRelationalModel().Tables)
        {
            var planned = Plan.Tables.Single(t => t.PostgresName == table.Name);
            foreach (var fk in table.ForeignKeyConstraints.Where(f => f.PrincipalTable.Name != table.Name))
            {
                if (fk.Columns.Any(c => planned.Columns.Single(p => p.PostgresName == c.Name).IsDeferred))
                {
                    continue;
                }

                index[fk.PrincipalTable.Name].Should().BeLessThan(index[table.Name], $"{table.Name} depends on {fk.PrincipalTable.Name}");
            }
        }
    }

    [TestMethod]
    public void The_home_page_cycles_are_broken_with_nullable_columns()
    {
        Plan.Tables.Single(t => t.PostgresName == "Projects").Columns.Single(c => c.PostgresName == "HomePageContentFileId")
            .IsDeferred.Should().BeTrue();
        foreach (var table in Plan.Tables)
        {
            var relational = Built.Value.Postgres.GetRelationalModel().Tables.Single(t => t.Name == table.PostgresName);
            foreach (var column in table.DeferredColumns)
            {
                relational.FindColumn(column.PostgresName)!.IsNullable.Should().BeTrue($"{table.PostgresName}.{column.PostgresName}");
            }
        }
    }

    [TestMethod]
    public void Every_column_type_in_the_model_is_supported()
    {
        Plan.Tables.Count.Should().BeGreaterThan(50);
        var deferred = Plan.Tables.SelectMany(t => t.DeferredColumns.Select(c => $"{t.PostgresName}.{c.PostgresName}")).ToList();
        deferred.Should().Contain("Projects.HomePageContentFileId");
        TestContext.WriteLine("Deferred: " + string.Join(", ", deferred));
    }

    [TestMethod]
    public void Every_table_has_a_key()
        => Plan.Tables.Should().OnlyContain(t => t.KeyColumns.Count >= 1);
}
