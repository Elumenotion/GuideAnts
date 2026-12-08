using FluentAssertions;
using GuideAntsApi.DatabaseCopy;

namespace GuideAntsApi.Tests.DatabaseCopy;

[TestClass]
public sealed class CopyCommandErrorTests
{
    [TestMethod]
    public async Task An_unexpected_error_before_anything_is_written_is_a_refusal_not_a_crash()
    {
        var output = new StringWriter();

        // Parses fine, but opening a connection with this authentication and no credentials throws something other than SqlException.
        var exit = await CopyCommand.RunAsync(
            ["--source", "Server=localhost,1;Initial Catalog=x;Authentication=Active Directory Password", "--target", "Host=localhost;Database=y"],
            output, CopyHooks.None, CancellationToken.None);

        exit.Should().Be(ExitCodes.Refused);
        output.ToString().Should().Contain("Refused:");
    }
}
