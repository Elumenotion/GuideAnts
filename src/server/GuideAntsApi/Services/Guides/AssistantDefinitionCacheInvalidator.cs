using AntRunner.Chat;

namespace GuideAntsApi.Services.Guides;

internal static class AssistantDefinitionCacheInvalidator
{
    public static void Invalidate(string assistantName)
    {
        // ClearCache and ClearRequestBuilderCache each clear both definition variants
        // (top-level and invocation), satisfying NFR-2's together-invalidation rule.
        AssistantUtility.ClearCache(assistantName);
        ThreadRun.ClearRequestBuilderCache(assistantName);
    }
}
