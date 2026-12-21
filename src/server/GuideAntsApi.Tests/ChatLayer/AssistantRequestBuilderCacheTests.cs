using AntRunner.Chat;
using AntRunner.ToolCalling;
using AntRunner.ToolCalling.Functions;
using FluentAssertions;

namespace GuideAntsApi.Tests.ChatLayer;

/// <summary>
/// The generation guard extracted with the cache (TryCommit /
/// Clear / TryGet). BuildAsync itself needs a reachable assistant catalog - see the note
/// on the W7/D7 coverage below.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class AssistantRequestBuilderCacheTests
{
    [TestInitialize]
    public void SetUp()
    {
        AssistantUtility.ClearAllCache();
        ToolContractRegistry.RefreshContracts();
    }

    [TestCleanup]
    public void TearDown() => AssistantUtility.ClearAllCache();

    [TestMethod]
    public void TryGet_UnknownKey_ReturnsFalse()
    {
        var cache = new AssistantRequestBuilderCache();

        cache.TryGet("no-such-assistant-" + Guid.NewGuid(), out _).Should().BeFalse();
    }

    [TestMethod]
    public void CacheKey_TopLevelAndInvocationVariants_AreDistinct()
    {
        AssistantRequestBuilderCache.CacheKey("Guide A", true)
            .Should().NotBe(AssistantRequestBuilderCache.CacheKey("Guide A", false));
        AssistantRequestBuilderCache.CacheKey("Guide A", true).Should().Be("global:Guide A");
    }

    [TestMethod]
    public void Clear_RemovesOnlyTheNamedAssistant_BothVariants()
    {
        var cache = new AssistantRequestBuilderCache();
        var name = "variant-clear-" + Guid.NewGuid();
        var other = "variant-keep-" + Guid.NewGuid();
        cache.TryCommit(AssistantRequestBuilderCache.CacheKey(name, true), cache.GetGeneration(AssistantRequestBuilderCache.CacheKey(name, true)), new Dictionary<string, ToolCaller> { ["t"] = Caller() }).Should().BeTrue();
        cache.TryCommit(AssistantRequestBuilderCache.CacheKey(name, false), cache.GetGeneration(AssistantRequestBuilderCache.CacheKey(name, false)), new Dictionary<string, ToolCaller> { ["t"] = Caller() }).Should().BeTrue();
        cache.TryCommit(AssistantRequestBuilderCache.CacheKey(other, true), cache.GetGeneration(AssistantRequestBuilderCache.CacheKey(other, true)), new Dictionary<string, ToolCaller> { ["t"] = Caller() }).Should().BeTrue();

        cache.Clear(name);

        cache.TryGet(name, out _, includeSubAgentTool: true).Should().BeFalse();
        cache.TryGet(name, out _, includeSubAgentTool: false).Should().BeFalse("Clear removes both variants of the assistant (NFR-2)");
        cache.TryGet(other, out _, includeSubAgentTool: true).Should().BeTrue();
    }

    [TestMethod]
    public void ClearAll_RemovesBothVariantsOfEveryAssistant()
    {
        var cache = new AssistantRequestBuilderCache();
        var name = "variant-all-" + Guid.NewGuid();
        foreach (var variant in new[] { true, false })
        {
            var key = AssistantRequestBuilderCache.CacheKey(name, variant);
            cache.TryCommit(key, cache.GetGeneration(key), new Dictionary<string, ToolCaller> { ["t"] = Caller() }).Should().BeTrue();
        }

        cache.ClearAll();

        cache.TryGet(name, out _, includeSubAgentTool: true).Should().BeFalse();
        cache.TryGet(name, out _, includeSubAgentTool: false).Should().BeFalse();
    }

    [TestMethod]
    public void TryCommit_CurrentGeneration_Commits()
    {
        var cache = new AssistantRequestBuilderCache();
        var name = "cache-commit-" + Guid.NewGuid();
        var key = AssistantRequestBuilderCache.CacheKey(name, true);

        cache.TryCommit(key, cache.GetGeneration(key), new Dictionary<string, ToolCaller> { ["t"] = Caller() })
            .Should().BeTrue();
        cache.TryGet(name, out var builders).Should().BeTrue();
        builders.Should().ContainKey("t");
    }

    [TestMethod]
    public void TryCommit_AfterClear_RejectsStaleGeneration()
    {
        var cache = new AssistantRequestBuilderCache();
        var name = "cache-stale-" + Guid.NewGuid();
        var key = AssistantRequestBuilderCache.CacheKey(name, true);
        var staleGeneration = cache.GetGeneration(key);

        cache.Clear(name);

        cache.TryCommit(key, staleGeneration, new Dictionary<string, ToolCaller> { ["t"] = Caller() })
            .Should().BeFalse("a build that raced a Clear must never publish stale builders");
        cache.TryGet(name, out _).Should().BeFalse();
    }

    // W7/D7 invariant (conversation_recall builder registered even when the assistant's
    // persisted tool list omits it) lives inside BuildAsync, which requires a reachable
    // assistant catalog: DatabaseStorage.GetAssistant rethrows any query failure (only a
    // missing connection string returns null), so BuildAsync cannot be exercised here
    // without SQL Server. That invariant is covered end-to-end by
    // ConversationRecallExposureTests, which runs the full ExecuteAsync path.

    private static ToolCaller Caller() =>
        new("https://unit.test", "/x", "post", "op",
            default(System.Text.Json.JsonElement), "application/json", [], []);

}

