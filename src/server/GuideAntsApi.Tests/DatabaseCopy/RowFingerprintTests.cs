using FluentAssertions;
using GuideAntsApi.DatabaseCopy;
using Pgvector;

namespace GuideAntsApi.Tests.DatabaseCopy;

[TestClass]
public sealed class RowFingerprintTests
{
    [TestMethod]
    public void Integer_widths_with_the_same_value_match()
        => RowFingerprint.Compute([(short)7, (byte)1]).Should().Be(RowFingerprint.Compute([7, 1L]));

    [TestMethod]
    public void Decimals_equal_in_value_match_whatever_their_scale()
        => RowFingerprint.Compute([1.50m]).Should().Be(RowFingerprint.Compute([1.5m]));

    [TestMethod]
    public void A_vector_and_a_float_array_with_the_same_floats_match()
        => RowFingerprint.Compute([new Vector(new[] { 1f, 0.5f })]).Should().Be(RowFingerprint.Compute([new[] { 1f, 0.5f }]));

    [TestMethod]
    public void Null_differs_from_an_empty_string()
        => RowFingerprint.Compute([null]).Should().NotBe(RowFingerprint.Compute([""]));

    [TestMethod]
    public void Value_boundaries_are_unambiguous()
        => RowFingerprint.Compute(["ab", "c"]).Should().NotBe(RowFingerprint.Compute(["a", "bc"]));

    [TestMethod]
    public void An_unknown_type_throws()
    {
        var act = () => RowFingerprint.Compute([new object()]);
        act.Should().Throw<NotSupportedException>();
    }

    [TestMethod]
    public void Key_text_is_stable()
    {
        var g = Guid.NewGuid();
        RowFingerprint.Key([g, "x"]).Should().Be($"{g:D}|x");
    }

    [TestMethod]
    public void Keys_with_the_separator_inside_a_value_do_not_collide()
        => RowFingerprint.Key(["a|b", "c"]).Should().NotBe(RowFingerprint.Key(["a", "b|c"]));

    [TestMethod]
    public void Dates_compare_by_ticks_whatever_their_kind()
    {
        var utc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var unspecified = DateTime.SpecifyKind(utc, DateTimeKind.Unspecified);
        RowFingerprint.Compute([utc]).Should().Be(RowFingerprint.Compute([unspecified]));
    }
}
