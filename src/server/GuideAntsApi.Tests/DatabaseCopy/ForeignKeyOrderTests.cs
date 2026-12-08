using FluentAssertions;
using GuideAntsApi.DatabaseCopy;

namespace GuideAntsApi.Tests.DatabaseCopy;

[TestClass]
public sealed class ForeignKeyOrderTests
{
    private static ForeignKeyEdge Edge(string name, string dependent, string principal, bool nullable)
        => new(name, dependent, principal, nullable);

    [TestMethod]
    public void Principals_come_before_dependents()
    {
        var order = ForeignKeyOrder.Compute(["B", "A"], [Edge("fk", "B", "A", false)]);
        order.Tables.Should().Equal("A", "B");
        order.DeferredForeignKeys.Should().BeEmpty();
    }

    [TestMethod]
    public void Self_references_do_not_block()
    {
        var order = ForeignKeyOrder.Compute(["A"], [Edge("fk", "A", "A", true)]);
        order.Tables.Should().Equal("A");
        order.DeferredForeignKeys.Should().BeEmpty();
    }

    [TestMethod]
    public void A_cycle_is_broken_at_the_table_with_fewest_nullable_blockers()
    {
        var order = ForeignKeyOrder.Compute(["A", "B"], [Edge("fk1", "A", "B", false), Edge("fk2", "B", "A", true)]);
        order.Tables.Should().Equal("B", "A");
        order.DeferredForeignKeys.Should().BeEquivalentTo(["fk2"]);
    }

    [TestMethod]
    public void A_table_blocked_by_a_required_key_is_never_chosen_to_break_a_cycle()
    {
        var order = ForeignKeyOrder.Compute(
            ["A", "B"],
            [Edge("n1", "A", "B", true), Edge("n2", "A", "B", true), Edge("req", "B", "A", false)]);
        order.Tables.Should().Equal("A", "B");
        order.DeferredForeignKeys.Should().BeEquivalentTo(["n1", "n2"]);
    }

    [TestMethod]
    public void Ties_are_broken_by_ordinal_table_name()
        => ForeignKeyOrder.Compute(["C", "A", "B"], []).Tables.Should().Equal("A", "B", "C");

    [TestMethod]
    public void A_cycle_of_required_keys_throws_naming_its_tables()
    {
        var act = () => ForeignKeyOrder.Compute(["A", "B"], [Edge("f1", "A", "B", false), Edge("f2", "B", "A", false)]);
        var ex = act.Should().Throw<ForeignKeyCycleException>().Which;
        ex.Tables.Should().Equal("A", "B");
        ex.Message.Should().Be("These tables form a foreign-key cycle with no nullable column to break it: A, B");
    }
}
