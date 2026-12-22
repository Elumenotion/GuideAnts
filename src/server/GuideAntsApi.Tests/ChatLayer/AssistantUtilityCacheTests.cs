using System.Collections;
using System.Reflection;
using AntRunner.Chat;
using AntRunner.ToolCalling.AssistantDefinitions;
using FluentAssertions;

namespace GuideAntsApi.Tests.ChatLayer;

[TestClass]
[DoNotParallelize]
public sealed class AssistantUtilityCacheTests
{
    [TestInitialize]
    public void SetUp()
    {
        AssistantUtility.ClearAllCache();
    }

    [TestCleanup]
    public void TearDown()
    {
        AssistantUtility.ClearAllCache();
    }

    [TestMethod]
    public void ClearCache_RemovesEntrySoNextLoadWouldMissCache()
    {
        SeedCache("Creative Guide", new AssistantDefinition { Name = "Creative Guide", Model = "gpt-4o" }, includeSubAgentTool: true);

        AssistantUtility.ClearCache("Creative Guide");

        GetCacheDictionary().Contains("global:Creative Guide").Should().BeFalse();
    }

    [TestMethod]
    public void ClearCache_RemovesBothVariants()
    {
        SeedCache("Variant Guide", new AssistantDefinition { Name = "Variant Guide" }, includeSubAgentTool: true);
        SeedCache("Variant Guide", new AssistantDefinition { Name = "Variant Guide" }, includeSubAgentTool: false);

        AssistantUtility.ClearCache("Variant Guide");

        GetCacheDictionary().Cast<DictionaryEntry>()
            .Should().NotContain(e => (string)e.Key == "global:Variant Guide" || ((string)e.Key).StartsWith("global:Variant Guide"));
    }

    [TestMethod]
    public void GenerateCacheKey_VariantsAreDistinct()
    {
        var method = typeof(AssistantUtility).GetMethod("GenerateCacheKey", BindingFlags.Static | BindingFlags.NonPublic)!;

        var topLevel = (string)method.Invoke(null, ["Guide A", true, null])!;
        var invocation = (string)method.Invoke(null, ["Guide A", false, null])!;

        topLevel.Should().NotBe(invocation);
        topLevel.Should().Be("global:Guide A");
    }

    [TestMethod]
    public void ClearAllCache_RemovesAllEntries()
    {
        SeedCache("Creative Guide", new AssistantDefinition { Name = "Creative Guide" });
        SeedCache("Search", new AssistantDefinition { Name = "Search" });

        AssistantUtility.ClearAllCache();

        GetCacheDictionary().Count.Should().Be(0);
    }

    [TestMethod]
    public void CachedAssistant_DoesNotUseTimeBasedExpiry()
    {
        var cacheType = typeof(AssistantUtility).GetNestedType("CachedAssistant", BindingFlags.NonPublic)!;
        cacheType.GetProperties().Select(p => p.Name).Should().NotContain("CachedAt");
        cacheType.GetProperties().Select(p => p.Name).Should().NotContain("Updated");
    }

    private static void SeedCache(string assistantName, AssistantDefinition definition, bool includeSubAgentTool = true)
    {
        var keyMethod = typeof(AssistantUtility).GetMethod("GenerateCacheKey", BindingFlags.Static | BindingFlags.NonPublic)!;
        var cacheKey = (string)keyMethod.Invoke(null, [assistantName, includeSubAgentTool, null])!;
        var cacheType = typeof(AssistantUtility).GetNestedType("CachedAssistant", BindingFlags.NonPublic)!;
        var entry = Activator.CreateInstance(cacheType, definition)!;
        var cache = GetCacheDictionary();
        cache[cacheKey] = entry;
    }

    private static IDictionary GetCacheDictionary()
    {
        return (IDictionary)typeof(AssistantUtility)
            .GetField("AssistantDefinitionCache", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;
    }
}
