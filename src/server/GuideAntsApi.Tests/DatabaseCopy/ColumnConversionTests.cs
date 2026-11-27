using FluentAssertions;
using GuideAntsApi.DatabaseCopy;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Database;
using GuideAntsApi.DataModel.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Pgvector;

namespace GuideAntsApi.Tests.DatabaseCopy;

[TestClass]
public sealed class ColumnConversionTests
{
    private static ApplicationDbContext NewPostgresContext()
    {
        var builder = new DbContextOptionsBuilder<ApplicationDbContext>();
        ApplicationDbContextOptions.Configure(builder, DatabaseProvider.Postgres, "Host=localhost;Database=unit", new DbProviderTuning());
        return new ApplicationDbContext(builder.Options);
    }

    private static ColumnConversion For<T>(string property, string storeType, bool vectorJson = false, bool sameConverterOnSqlServer = false)
    {
        using var context = NewPostgresContext();
        var p = context.Model.FindEntityType(typeof(T))!.FindProperty(property)!;
        var converter = (p.GetValueConverter() ?? p.GetTypeMapping().Converter) as ValueConverter;
        return new ColumnConversion(sameConverterOnSqlServer ? converter : null, converter, storeType, vectorJson);
    }

    private static List<ChangeKind> Run(ColumnConversion c, object? value, out object? result)
    {
        var changes = new List<ChangeKind>();
        result = c.ToPostgres(value, changes.Add);
        return changes;
    }

    [TestMethod]
    public void Nul_is_replaced_and_counted()
    {
        var changes = Run(For<NotebookConversationMessage>("Content", "text"), "a\0b", out var result);
        result.Should().Be("a�b");
        changes.Should().Equal(ChangeKind.NulReplaced);
    }

    [TestMethod]
    public void Lone_surrogates_are_replaced_and_counted_once_per_value()
    {
        var changes = Run(For<NotebookConversation>("Title", "text"), "x\uD83Dy\uDC00z", out var result);
        result.Should().Be("x�y�z");
        changes.Should().Equal(ChangeKind.LoneSurrogateReplaced);
    }

    [TestMethod]
    public void A_valid_surrogate_pair_is_unchanged_and_not_counted()
    {
        var changes = Run(For<NotebookConversation>("Title", "text"), "trip 🧳", out var result);
        result.Should().Be("trip 🧳");
        changes.Should().BeEmpty();
    }

    [TestMethod]
    public void Sub_microsecond_ticks_are_cut_marked_utc_and_counted()
    {
        var original = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Unspecified).AddTicks(1234567);
        var changes = Run(For<Project>("Created", "timestamp with time zone"), original, out var result);
        var cut = (DateTime)result!;
        cut.Ticks.Should().Be(original.Ticks - 7);
        cut.Kind.Should().Be(DateTimeKind.Utc);
        changes.Should().Equal(ChangeKind.DateCutToMicroseconds);
    }

    [TestMethod]
    public void A_whole_microsecond_date_is_not_counted()
    {
        var original = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc).AddTicks(1230);
        var changes = Run(For<Project>("Created", "timestamp with time zone"), original, out var result);
        ((DateTime)result!).Ticks.Should().Be(original.Ticks);
        changes.Should().BeEmpty();
    }

    [TestMethod]
    public void DateTime_MaxValue_is_kept_and_not_counted()
    {
        var changes = Run(For<Project>("Created", "timestamp with time zone"), DateTime.MaxValue, out var result);
        ((DateTime)result!).Should().Be(DateTime.MaxValue);
        changes.Should().BeEmpty();
    }

    [TestMethod]
    public void A_byte_enum_reaches_postgres_as_smallint()
    {
        // SQL Server stores the enum as tinyint; the same ValueConverter exists on both sides.
        var changes = Run(For<ProjectScheduledJob>("JobType", "smallint", sameConverterOnSqlServer: true), (byte)1, out var result);
        result.Should().BeOfType<short>().Which.Should().Be(1);
        changes.Should().BeEmpty();
    }

    [TestMethod]
    public void Vector_json_becomes_a_pgvector_with_identical_floats()
    {
        var floats = new[] { 1f, 0.33333334f, -0.5f, 1e-7f };
        var changes = Run(For<DocumentChunk>("Embedding", "vector(1536)", vectorJson: true), "[1,0.33333334,-0.5,1E-07]", out var result);
        var back = result.Should().BeOfType<Vector>().Subject.ToArray();
        back.Select(BitConverter.SingleToInt32Bits).Should().Equal(floats.Select(BitConverter.SingleToInt32Bits));
        changes.Should().BeEmpty();
    }

    [TestMethod]
    public void DBNull_and_null_stay_null()
    {
        var c = For<NotebookConversation>("Title", "text");
        c.ToPostgres(DBNull.Value, null).Should().BeNull();
        c.ToPostgres(null, null).Should().BeNull();
    }

    [TestMethod]
    public void Changes_are_counted_per_table_and_column_in_order()
    {
        var counts = new ChangeCounts();
        counts.Add("B", "x", ChangeKind.NulReplaced);
        counts.Add("A", "y", ChangeKind.NulReplaced);
        counts.Add("A", "y", ChangeKind.NulReplaced);
        counts.Add("A", "x", ChangeKind.DateCutToMicroseconds);
        counts.Entries.Select(e => (e.Table, e.Column, e.Kind, e.Values)).Should().Equal(
            ("A", "x", ChangeKind.DateCutToMicroseconds, 1L),
            ("A", "y", ChangeKind.NulReplaced, 2L),
            ("B", "x", ChangeKind.NulReplaced, 1L));
    }
}
