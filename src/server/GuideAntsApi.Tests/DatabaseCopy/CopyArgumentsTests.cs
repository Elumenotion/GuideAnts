using FluentAssertions;
using GuideAntsApi.DatabaseCopy;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace GuideAntsApi.Tests.DatabaseCopy;

[TestClass]
public sealed class CopyArgumentsTests
{
    private const string Sql = "Server=localhost,1434;Initial Catalog=guideants-dev;User ID=sa;Password=p;TrustServerCertificate=True";
    private const string Pg = "Host=127.0.0.1;Port=5433;Database=guideants-dev;Username=guideants;Password=p";

    [TestMethod]
    public void Parses_source_target_and_replace()
    {
        var r = CopyArgumentsParser.Parse(["--source", Sql, "--target", Pg, "--replace"]);
        r.Error.Should().BeNull();
        r.Arguments!.Replace.Should().BeTrue();
        new SqlConnectionStringBuilder(r.Arguments.SourceConnectionString).InitialCatalog.Should().Be("guideants-dev");
        new NpgsqlConnectionStringBuilder(r.Arguments.TargetConnectionString).Database.Should().Be("guideants-dev");
    }

    [TestMethod]
    public void Replace_is_off_unless_given()
        => CopyArgumentsParser.Parse(["--source", Sql, "--target", Pg]).Arguments!.Replace.Should().BeFalse();

    [TestMethod]
    public void Parsed_connection_strings_turn_pooling_off_and_name_the_application()
    {
        var a = CopyArgumentsParser.Parse(["--source", Sql, "--target", Pg]).Arguments!;
        var sql = new SqlConnectionStringBuilder(a.SourceConnectionString);
        var pg = new NpgsqlConnectionStringBuilder(a.TargetConnectionString);
        sql.Pooling.Should().BeFalse();
        sql.ApplicationName.Should().Be("GuideAnts database copy");
        pg.Pooling.Should().BeFalse();
        pg.ApplicationName.Should().Be("GuideAnts database copy");
    }

    [TestMethod]
    public void Passwords_with_separators_survive_normalization()
    {
        var source = new SqlConnectionStringBuilder(Sql) { Password = "a;b='c\"" }.ConnectionString;
        var target = new NpgsqlConnectionStringBuilder(Pg) { Password = "x;y=z'" }.ConnectionString;
        var a = CopyArgumentsParser.Parse(["--source", source, "--target", target]).Arguments!;
        new SqlConnectionStringBuilder(a.SourceConnectionString).Password.Should().Be("a;b='c\"");
        new NpgsqlConnectionStringBuilder(a.TargetConnectionString).Password.Should().Be("x;y=z'");
    }

    [TestMethod]
    public void Requires_both_connection_strings()
    {
        CopyArgumentsParser.Parse(["--target", Pg]).Error.Should().Be("--source is required.");
        CopyArgumentsParser.Parse(["--source", Sql]).Error.Should().Be("--target is required.");
    }

    [TestMethod]
    public void Rejects_unknown_and_repeated_arguments()
    {
        CopyArgumentsParser.Parse(["--source", Sql, "--target", Pg, "--force"]).Error.Should().Be("Unknown argument '--force'.");
        CopyArgumentsParser.Parse(["--source", Sql, "--source", Sql, "--target", Pg]).Error.Should().Be("--source was given more than once.");
        CopyArgumentsParser.Parse(["--source"]).Error.Should().Be("--source needs a value.");
    }

    [TestMethod]
    public void Rejects_swapped_connection_strings()
    {
        CopyArgumentsParser.Parse(["--source", Pg, "--target", Pg]).Error.Should().StartWith("--source is not a SQL Server connection string");
        CopyArgumentsParser.Parse(["--source", Sql, "--target", Sql]).Error.Should().StartWith("--target is not a Postgres connection string");
    }

    [TestMethod]
    public void Requires_a_database_name_on_both_sides()
    {
        var noCatalog = "Server=localhost,1434;User ID=sa;Password=p";
        var noDatabase = "Host=127.0.0.1;Username=u;Password=p";
        CopyArgumentsParser.Parse(["--source", noCatalog, "--target", Pg]).Error.Should().Be("--source must name a database (Initial Catalog).");
        CopyArgumentsParser.Parse(["--source", Sql, "--target", noDatabase]).Error.Should().Be("--target must name a database (Database).");
    }

    [TestMethod]
    [DataRow("--help")]
    [DataRow("-h")]
    public void Help_is_recognized(string flag)
    {
        var r = CopyArgumentsParser.Parse([flag]);
        r.HelpRequested.Should().BeTrue();
        r.Error.Should().BeNull();
    }
}
