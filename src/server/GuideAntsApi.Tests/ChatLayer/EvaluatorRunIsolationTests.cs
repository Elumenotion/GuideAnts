using AntRunner.Chat;
using AntRunner.Chat.Abstractions;
using FluentAssertions;

namespace GuideAntsApi.Tests.ChatLayer;

/// <summary>
/// Regression guard for the evaluator handler fix: nested evaluator runs must not stream
/// or announce into the parent conversation (pre-refactor ThreadRun.cs:907 passed
/// onMessage: null, onStream: null). The engine entry RunCoreAsync is the only place that
/// could regress, so the source contract is pinned here; the behavioral half asserts that
/// EvaluatorRunner returns the engine's LastMessage without touching its own handlers.
/// </summary>
[TestClass]
public sealed class EvaluatorRunIsolationTests
{
    [TestMethod]
    public void RunCoreAsync_DoesNotForwardParentMessageOrStreamHandlers()
    {
        // Locate the RunCoreAsync body and assert it passes null handlers, not parent.OnMessage/OnStream.
        var repoRoot = LocateRepoRoot();
        var source = File.ReadAllText(Path.Combine(
            repoRoot, "src", "server", "AntRunner.Chat", "AntRunner.Chat", "ThreadRun.cs"));

        var start = source.IndexOf("private static Task<ChatRunOutput?> RunCoreAsync(", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "RunCoreAsync must exist as the engine entry");

        // The body runs to the next method after it (whatever that method turns out to be).
        var nextMethod = source.IndexOf("public static async Task", start + 1, StringComparison.Ordinal);
        nextMethod.Should().BeGreaterThan(start);
        var body = source[start..nextMethod];

        body.Should().Contain("onMessage: null", "evaluator runs must not announce into the parent conversation");
        body.Should().Contain("onStream: null", "evaluator runs must not stream into the parent conversation");
        body.Should().NotContain("parent.OnMessage");
        body.Should().NotContain("parent.OnStream");
    }

    [TestMethod]
    public async Task EvaluateOnceAsync_ReturnsEngineLastMessage_ViaInjectedDelegate()
    {
        ChatRunOptions? capturedOptions = null;
        var output = new ChatRunOutput { LastMessage = "evaluator verdict" };

        var runner = new EvaluatorRunner(opts =>
        {
            capturedOptions = opts;
            return Task.FromResult<ChatRunOutput?>(output);
        });

        var result = await runner.EvaluateOnceAsync(
            new ChatRunOptions { AssistantName = "eval", Instructions = "judge" },
            httpClient: null,
            ctx: null!,
            CancellationToken.None);

        result.Should().Be("evaluator verdict");
        capturedOptions!.AssistantName.Should().Be("eval");
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "guideants-swagger.json")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("repo root not found from test base directory");
    }
}
